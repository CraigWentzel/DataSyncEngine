using DataSyncEngine.Services;
using DataSyncEngine.Workers;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddScoped<DataSyncService>();
builder.Services.AddSingleton<FolderWatcherWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<FolderWatcherWorker>());

WebApplication app = builder.Build();

// LOCAL-ONLY prototype: do not deploy without authentication and access controls.
app.UseHttpsRedirection();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();

app.Run();
