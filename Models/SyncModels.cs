namespace DataSyncEngine.Models
{
    public class SyncRunSummary
    {
        public int RunId { get; set; }
        public string FileName { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; }
        public DateTime CompletedAtUtc { get; set; }
        public int TotalRows { get; set; }
        public int SucceededRows { get; set; }
        public int FailedRows { get; set; }
        public string Status { get; set; } = string.Empty;
    }

    public class SyncRowError
    {
        public int ErrorId { get; set; }
        public int RunId { get; set; }
        public int LineNumber { get; set; }
        public string RawContent { get; set; } = string.Empty;
        public string ErrorReason { get; set; } = string.Empty;
    }

    public class SyncedInvoice
    {
        public string InvoiceNumber { get; set; } = string.Empty;
        public string SupplierCode { get; set; } = string.Empty;
        public DateTime InvoiceDate { get; set; }
        public decimal Amount { get; set; }
        public DateTime ImportedAtUtc { get; set; }
    }
}
