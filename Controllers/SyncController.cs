using DataSyncEngine.Models;
using DataSyncEngine.Services;
using DataSyncEngine.Workers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace DataSyncEngine.Controllers
{
    [ApiController]
    [Route("api/sync")]
    public class SyncController : ControllerBase
    {
        private readonly DataSyncService _syncService;
        private readonly FolderWatcherWorker _worker;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<SyncController> _logger;

        public SyncController(
            DataSyncService syncService,
            FolderWatcherWorker worker,
            IWebHostEnvironment env,
            ILogger<SyncController> logger)
        {
            _syncService = syncService;
            _worker = worker;
            _env = env;
            _logger = logger;
        }

        [HttpGet("runs")]
        public async Task<ActionResult<List<SyncRunSummary>>> GetRuns(CancellationToken token)
        {
            try
            {
                return Ok(await _syncService.GetRecentRunsAsync(token));
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Failed to fetch sync runs.");
                return StatusCode(503, new { message = "Database unavailable." });
            }
        }

        [HttpGet("runs/{runId:int}/errors")]
        public async Task<ActionResult<List<SyncRowError>>> GetRunErrors(int runId, CancellationToken token)
        {
            try
            {
                return Ok(await _syncService.GetRunErrorsAsync(runId, token));
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Failed to fetch errors for RunId {RunId}", runId);
                return StatusCode(503, new { message = "Database unavailable." });
            }
        }

        [HttpGet("invoices")]
        public async Task<ActionResult<List<SyncedInvoice>>> GetInvoices(CancellationToken token)
        {
            try
            {
                return Ok(await _syncService.GetRecentInvoicesAsync(token));
            }
            catch (SqlException ex)
            {
                _logger.LogError(ex, "Failed to fetch synced invoices.");
                return StatusCode(503, new { message = "Database unavailable." });
            }
        }

        [HttpPost("simulate-drop")]
        public async Task<IActionResult> SimulateDrop(CancellationToken token)
        {
            string dropFolder = Path.Combine(_env.ContentRootPath, "DropZone");
            Directory.CreateDirectory(dropFolder);

            string batchTag = DateTime.UtcNow.ToString("HHmmss");
            string fileName = $"supplier_batch_{batchTag}.csv";
            string fullPath = Path.Combine(dropFolder, fileName);

            string sampleCsv = string.Join(Environment.NewLine, new[]
            {
                "InvoiceNumber,SupplierCode,InvoiceDate,Amount",
                $"INV-{batchTag}-01,SUP-100,2026-12-30,1450.00",
                $"INV-{batchTag}-02,SUP-200,2026-12-30,3200.50",
                $"INV-{batchTag}-03,SUP-999,2026-12-30,500.00",
                $"INV-{batchTag}-04,SUP-300,bad-date,-95.00"
            });

            await System.IO.File.WriteAllTextAsync(fullPath, sampleCsv, token);
            int processed = await _worker.ScanAndProcessAsync(token);

            return Ok(new { message = $"Dropped and processed {fileName}", filesProcessed = processed });
        }

        [HttpPost("simulate-fix")]
        public async Task<IActionResult> SimulateFix(CancellationToken token)
        {
            string dropFolder = Path.Combine(_env.ContentRootPath, "DropZone");
            Directory.CreateDirectory(dropFolder);

            string batchTag = DateTime.UtcNow.ToString("HHmmss");
            string fileName = $"correction_batch_{batchTag}.csv";
            string fullPath = Path.Combine(dropFolder, fileName);

            string fixedCsv = string.Join(Environment.NewLine, new[]
            {
                "InvoiceNumber,SupplierCode,InvoiceDate,Amount",
                $"INV-FIX-{batchTag}-03,SUP-999,2026-12-30,500.00",
                $"INV-FIX-{batchTag}-04,SUP-300,2026-12-30,95.00"
            });

            await System.IO.File.WriteAllTextAsync(fullPath, fixedCsv, token);
            int processed = await _worker.ScanAndProcessAsync(token);

            return Ok(new { message = $"Dropped and reconciled {fileName}", filesProcessed = processed });
        }

    }
}
