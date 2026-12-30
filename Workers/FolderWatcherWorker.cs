using DataSyncEngine.Models;
using DataSyncEngine.Services;

namespace DataSyncEngine.Workers
{
    public class FolderWatcherWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<FolderWatcherWorker> _logger;
        private readonly string _watchFolder;
        private readonly TimeSpan _pollInterval;

        public FolderWatcherWorker(
            IServiceScopeFactory scopeFactory,
            IConfiguration configuration,
            IWebHostEnvironment env,
            ILogger<FolderWatcherWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            string relativeFolder = configuration["SyncSettings:WatchFolder"] ?? "DropZone";
            _watchFolder = Path.Combine(env.ContentRootPath, relativeFolder);
            int seconds = int.TryParse(configuration["SyncSettings:PollIntervalSeconds"], out int s) ? s : 5;
            _pollInterval = TimeSpan.FromSeconds(seconds);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            Directory.CreateDirectory(_watchFolder);
            Directory.CreateDirectory(Path.Combine(_watchFolder, "Processed"));
            Directory.CreateDirectory(Path.Combine(_watchFolder, "Failed"));

            _logger.LogInformation("FolderWatcherWorker monitoring: {Folder}", _watchFolder);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ScanAndProcessAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Error during folder scan cycle.");
                }

                await Task.Delay(_pollInterval, stoppingToken);
            }
        }

        public async Task<int> ScanAndProcessAsync(CancellationToken token)
        {
            string[] csvFiles = Directory.GetFiles(_watchFolder, "*.csv");
            int processedCount = 0;

            foreach (string filePath in csvFiles)
            {
                string fileName = Path.GetFileName(filePath);
                string timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");

                try
                {
                    using IServiceScope scope = _scopeFactory.CreateScope();
                    DataSyncService syncService = scope.ServiceProvider.GetRequiredService<DataSyncService>();

                    SyncRunSummary summary = await syncService.ProcessCsvFileAsync(filePath, token);
                    string targetSubfolder = summary.Status == "Failed" ? "Failed" : "Processed";
                    string destPath = Path.Combine(_watchFolder, targetSubfolder, $"{timestamp}_{fileName}");

                    File.Move(filePath, destPath, overwrite: true);
                    processedCount++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to process file {File}", fileName);
                    string failPath = Path.Combine(_watchFolder, "Failed", $"{timestamp}_ERR_{fileName}");
                    if (File.Exists(filePath))
                    {
                        File.Move(filePath, failPath, overwrite: true);
                    }
                }
            }

            return processedCount;
        }
    }
}
