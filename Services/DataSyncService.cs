using System.Globalization;
using DataSyncEngine.Models;
using Microsoft.Data.SqlClient;

namespace DataSyncEngine.Services
{
    public class DataSyncService
    {
        private readonly string _connectionString;
        private readonly ILogger<DataSyncService> _logger;

        public DataSyncService(IConfiguration configuration, ILogger<DataSyncService> logger)
        {
            _connectionString = configuration.GetConnectionString("SqlServer")
                ?? throw new InvalidOperationException("SqlServer connection string is missing.");
            _logger = logger;
        }

        public async Task<SyncRunSummary> ProcessCsvFileAsync(string filePath, CancellationToken token)
        {
            string fileName = Path.GetFileName(filePath);
            DateTime startedAt = DateTime.UtcNow;
            string[] lines = await File.ReadAllLinesAsync(filePath, token);

            List<(int LineNumber, string Raw, string Reason)> errors = new List<(int, string, string)>();
            List<SyncedInvoice> validInvoices = new List<SyncedInvoice>();
            HashSet<string> batchInvoiceNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using SqlConnection connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(token);

            Dictionary<string, bool> suppliers = await LoadSuppliersAsync(connection, token);
            HashSet<string> existingInvoices = await LoadExistingInvoicesAsync(connection, token);

            int totalDataRows = 0;

            for (int i = 1; i < lines.Length; i++) // Skip header row at index 0
            {
                string rawLine = lines[i].Trim();
                if (string.IsNullOrWhiteSpace(rawLine)) continue;

                totalDataRows++;
                int lineNumber = i + 1;
                string[] parts = rawLine.Split(',');

                if (parts.Length != 4)
                {
                    errors.Add((lineNumber, rawLine, "Expected 4 columns: InvoiceNumber,SupplierCode,InvoiceDate,Amount"));
                    continue;
                }

                string invoiceNumber = parts[0].Trim();
                string supplierCode = parts[1].Trim().ToUpperInvariant();
                string dateText = parts[2].Trim();
                string amountText = parts[3].Trim();

                if (string.IsNullOrWhiteSpace(invoiceNumber))
                {
                    errors.Add((lineNumber, rawLine, "InvoiceNumber is required."));
                    continue;
                }

                if (existingInvoices.Contains(invoiceNumber) || !batchInvoiceNumbers.Add(invoiceNumber))
                {
                    errors.Add((lineNumber, rawLine, $"Duplicate InvoiceNumber '{invoiceNumber}'."));
                    continue;
                }

                if (!suppliers.TryGetValue(supplierCode, out bool isActive))
                {
                    errors.Add((lineNumber, rawLine, $"Unknown SupplierCode '{supplierCode}'."));
                    continue;
                }

                if (!isActive)
                {
                    errors.Add((lineNumber, rawLine, $"SupplierCode '{supplierCode}' is inactive."));
                    continue;
                }

                if (!DateTime.TryParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime invoiceDate))
                {
                    errors.Add((lineNumber, rawLine, $"Invalid date '{dateText}'. Expected yyyy-MM-dd."));
                    continue;
                }

                if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal amount) || amount <= 0)
                {
                    errors.Add((lineNumber, rawLine, $"Invalid amount '{amountText}'. Must be greater than 0."));
                    continue;
                }

                validInvoices.Add(new SyncedInvoice
                {
                    InvoiceNumber = invoiceNumber,
                    SupplierCode = supplierCode,
                    InvoiceDate = invoiceDate,
                    Amount = amount
                });
            }

            string status = errors.Count == 0
                ? "Completed"
                : (validInvoices.Count > 0 ? "CompletedWithErrors" : "Failed");

            DateTime completedAt = DateTime.UtcNow;

            await using SqlTransaction transaction = (SqlTransaction)await connection.BeginTransactionAsync(token);
            try
            {
                int runId = await InsertRunLogAsync(connection, transaction, fileName, startedAt, completedAt,
                    totalDataRows, validInvoices.Count, errors.Count, status, token);

                foreach (SyncedInvoice inv in validInvoices)
                {
                    await InsertInvoiceAsync(connection, transaction, inv, token);
                }

                foreach ((int LineNumber, string Raw, string Reason) err in errors)
                {
                    await InsertRowErrorAsync(connection, transaction, runId, err.LineNumber, err.Raw, err.Reason, token);
                }

                await transaction.CommitAsync(token);
                _logger.LogInformation("Processed {File}: {Valid} valid, {Errors} rejected.", fileName, validInvoices.Count, errors.Count);

                return new SyncRunSummary
                {
                    RunId = runId,
                    FileName = fileName,
                    StartedAtUtc = startedAt,
                    CompletedAtUtc = completedAt,
                    TotalRows = totalDataRows,
                    SucceededRows = validInvoices.Count,
                    FailedRows = errors.Count,
                    Status = status
                };
            }
            catch
            {
                await transaction.RollbackAsync(token);
                throw;
            }
        }

        public async Task<List<SyncRunSummary>> GetRecentRunsAsync(CancellationToken token)
        {
            const string sql = @"
SELECT TOP 20 RunId, FileName, StartedAtUtc, CompletedAtUtc, TotalRows, SucceededRows, FailedRows, Status
FROM dbo.SyncRunLogs
ORDER BY RunId DESC;";

            List<SyncRunSummary> runs = new List<SyncRunSummary>();
            await using SqlConnection connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(token);
            await using SqlCommand cmd = new SqlCommand(sql, connection);
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                runs.Add(new SyncRunSummary
                {
                    RunId = reader.GetInt32(0),
                    FileName = reader.GetString(1),
                    StartedAtUtc = reader.GetDateTime(2),
                    CompletedAtUtc = reader.GetDateTime(3),
                    TotalRows = reader.GetInt32(4),
                    SucceededRows = reader.GetInt32(5),
                    FailedRows = reader.GetInt32(6),
                    Status = reader.GetString(7)
                });
            }
            return runs;
        }

        public async Task<List<SyncRowError>> GetRunErrorsAsync(int runId, CancellationToken token)
        {
            const string sql = @"
SELECT ErrorId, RunId, LineNumber, RawContent, ErrorReason
FROM dbo.SyncRowErrors
WHERE RunId = @RunId
ORDER BY LineNumber ASC;";

            List<SyncRowError> list = new List<SyncRowError>();
            await using SqlConnection connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(token);
            await using SqlCommand cmd = new SqlCommand(sql, connection);
            cmd.Parameters.AddWithValue("@RunId", runId);
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                list.Add(new SyncRowError
                {
                    ErrorId = reader.GetInt32(0),
                    RunId = reader.GetInt32(1),
                    LineNumber = reader.GetInt32(2),
                    RawContent = reader.GetString(3),
                    ErrorReason = reader.GetString(4)
                });
            }
            return list;
        }

        public async Task<List<SyncedInvoice>> GetRecentInvoicesAsync(CancellationToken token)
        {
            const string sql = @"
SELECT TOP 25 InvoiceNumber, SupplierCode, InvoiceDate, Amount, ImportedAtUtc
FROM dbo.SyncedInvoices
ORDER BY InvoiceId DESC;";

            List<SyncedInvoice> invoices = new List<SyncedInvoice>();
            await using SqlConnection connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(token);
            await using SqlCommand cmd = new SqlCommand(sql, connection);
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                invoices.Add(new SyncedInvoice
                {
                    InvoiceNumber = reader.GetString(0),
                    SupplierCode = reader.GetString(1),
                    InvoiceDate = reader.GetDateTime(2),
                    Amount = reader.GetDecimal(3),
                    ImportedAtUtc = reader.GetDateTime(4)
                });
            }
            return invoices;
        }

        private static async Task<Dictionary<string, bool>> LoadSuppliersAsync(SqlConnection conn, CancellationToken token)
        {
            Dictionary<string, bool> map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            await using SqlCommand cmd = new SqlCommand("SELECT SupplierCode, IsActive FROM dbo.Suppliers;", conn);
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                map[reader.GetString(0)] = reader.GetBoolean(1);
            }
            return map;
        }

        private static async Task<HashSet<string>> LoadExistingInvoicesAsync(SqlConnection conn, CancellationToken token)
        {
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using SqlCommand cmd = new SqlCommand("SELECT InvoiceNumber FROM dbo.SyncedInvoices;", conn);
            await using SqlDataReader reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                set.Add(reader.GetString(0));
            }
            return set;
        }

        private static async Task<int> InsertRunLogAsync(SqlConnection conn, SqlTransaction tx, string fileName,
            DateTime started, DateTime completed, int total, int succeeded, int failed, string status, CancellationToken token)
        {
            const string sql = @"
INSERT INTO dbo.SyncRunLogs (FileName, StartedAtUtc, CompletedAtUtc, TotalRows, SucceededRows, FailedRows, Status)
OUTPUT INSERTED.RunId
VALUES (@FileName, @Started, @Completed, @Total, @Succeeded, @Failed, @Status);";

            await using SqlCommand cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@FileName", fileName);
            cmd.Parameters.AddWithValue("@Started", started);
            cmd.Parameters.AddWithValue("@Completed", completed);
            cmd.Parameters.AddWithValue("@Total", total);
            cmd.Parameters.AddWithValue("@Succeeded", succeeded);
            cmd.Parameters.AddWithValue("@Failed", failed);
            cmd.Parameters.AddWithValue("@Status", status);
            object? scalar = await cmd.ExecuteScalarAsync(token);
            return Convert.ToInt32(scalar);
        }

        private static async Task InsertInvoiceAsync(SqlConnection conn, SqlTransaction tx, SyncedInvoice inv, CancellationToken token)
        {
            const string sql = @"
INSERT INTO dbo.SyncedInvoices (InvoiceNumber, SupplierCode, InvoiceDate, Amount)
VALUES (@InvoiceNumber, @SupplierCode, @InvoiceDate, @Amount);";

            await using SqlCommand cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@InvoiceNumber", inv.InvoiceNumber);
            cmd.Parameters.AddWithValue("@SupplierCode", inv.SupplierCode);
            cmd.Parameters.AddWithValue("@InvoiceDate", inv.InvoiceDate);
            cmd.Parameters.AddWithValue("@Amount", inv.Amount);
            await cmd.ExecuteNonQueryAsync(token);
        }

        private static async Task InsertRowErrorAsync(SqlConnection conn, SqlTransaction tx, int runId,
            int lineNumber, string rawContent, string reason, CancellationToken token)
        {
            const string sql = @"
INSERT INTO dbo.SyncRowErrors (RunId, LineNumber, RawContent, ErrorReason)
VALUES (@RunId, @LineNumber, @RawContent, @ErrorReason);";

            await using SqlCommand cmd = new SqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("@RunId", runId);
            cmd.Parameters.AddWithValue("@LineNumber", lineNumber);
            cmd.Parameters.AddWithValue("@RawContent", rawContent.Length > 500 ? rawContent[..500] : rawContent);
            cmd.Parameters.AddWithValue("@ErrorReason", reason);
            await cmd.ExecuteNonQueryAsync(token);
        }
    }
}
