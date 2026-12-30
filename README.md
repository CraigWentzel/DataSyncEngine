# Automated Data Sync & Reconciliation Engine

A local-only ASP.NET Core (.NET 10) background worker and operations dashboard that watches a local drop folder for incoming supplier invoice CSV files, validates every record against SQL Server business rules, commits valid rows inside an atomic `SqlTransaction`, and logs row-level reconciliation errors.

![Data Sync & Reconciliation Engine Dashboard](dashboard-preview.png)

## Features
- **Background Folder Watcher:** `FolderWatcherWorker` (`BackgroundService`) polls the `DropZone` directory for incoming `.csv` files and automatically archives processed or failed batches.
- **Transactional Validation Engine:** `DataSyncService` uses `Microsoft.Data.SqlClient` (ADO.NET) to verify active supplier codes, duplicate invoice numbers, date formats (`yyyy-MM-dd`), and positive decimal amounts before committing inside a `SqlTransaction`.
- **Audit & Error Logging:** Records batch metrics in `SyncRunLogs` and captures line-by-line rejection reasons in `SyncRowErrors`.
- **Operations Dashboard:** Lightweight static HTML/CSS/JS UI in `wwwroot` featuring live KPI summary cards, a one-click **Simulate CSV Drop** test trigger, and expandable row error inspection.

## Local Setup & Database Schema
1. **Database:** Run the setup script in SQL Server Management Studio (SSMS) to create `DataSyncEngineDB` along with the `Suppliers`, `SyncedInvoices`, `SyncRunLogs`, and `SyncRowErrors` tables.
2. **Configuration:** Update `ConnectionStrings:SqlServer` in `appsettings.json` with your local SQL Server instance name (e.g., `localhost` or `.\SQLEXPRESS`).
3. **Security Notice:** This prototype uses Windows Authentication (`Integrated Security=True`) and has no user authentication layer. It is intended strictly for local development and portfolio demonstration.

