<div align="center">
  <img src="db-sharper/Assets/app-icon.png" alt="DbSharper icon" width="96" />
  <h1>DbSharper</h1>
  <p><strong>A fast, lightweight, NativeAOT cross-platform SQL desktop client built with .NET and Avalonia UI.</strong></p>

  <p>
    <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white" alt=".NET 11" />
    <img src="https://img.shields.io/badge/Avalonia%20UI-12-8B44AC" alt="Avalonia UI 12" />
    <img src="https://img.shields.io/badge/Build-NativeAOT-0EA5E9" alt="NativeAOT" />
    <a href="LICENSE.txt">
      <img src="https://img.shields.io/badge/License-Apache--2.0-22C55E" alt="License: Apache-2.0" />
    </a>
  </p>
</div>

<p align="center">
  <img src="docs/screenshot.png" alt="DbSharper workspace screenshot" width="100%" />
</p>

---

## Overview

**DbSharper** is a native cross-platform database management and SQL query desktop application designed for speed, low memory usage, and safe production workflows. Built on `.NET 11` and `Avalonia UI 12` with NativeAOT support, it connects directly to **SQLite**, **PostgreSQL**, **MySQL**, and **MariaDB** without heavy runtime overhead.

---

## Supported Databases

| Engine | Driver | Highlights |
| :--- | :--- | :--- |
| **SQLite** | `Microsoft.Data.Sqlite` | File-based databases, SQLite Online Backup API, and a one-click sample e-commerce Demo Database creator |
| **PostgreSQL** | `Npgsql` | Multi-database switching, schema explorer, JSON `EXPLAIN` / `EXPLAIN ANALYZE`, `pg_dump` / `pg_restore` / `psql` & built-in C# backup/restore/copy |
| **MySQL** | `MySqlConnector` | Multi-database switching, schema explorer, JSON `EXPLAIN`, `mysqldump` / `mysql` & built-in C# backup/restore/copy |
| **MariaDB** | `MySqlConnector` | Dedicated engine support, `mariadb-dump` / `mariadb` & built-in C# backup/restore/copy |

---

## Features

### SQL Editor & Querying
- **Rich SQL Editor**: Powered by `AvaloniaEdit` with theme-aware SQL syntax highlighting, line numbers, and current-line highlighting.
- **Per-Statement Gutter Run Icons**: Clickable run icons in the left editor gutter let you execute individual statements directly.
- **Flexible Execution**: Run the statement at the caret/selection (`Ctrl+Enter` / `F5`) or execute all statements in the tab (`Ctrl+Shift+Enter`).
- **Schema- & Alias-Aware Autocomplete**: Suggests tables, views, columns (including dot-completion on table names, aliases, and schemas), foreign-key `JOIN ... ON` conditions, SQL keywords, and functions (`Ctrl+Space` or `.`).
- **SQL Formatting & Execution Plans**: Built-in SQL formatter (`Ctrl+Shift+F`) and structured `EXPLAIN` (`Ctrl+E`) / `EXPLAIN ANALYZE` plan viewer.
- **Persistent Script Tabs & History**: Per-database workspaces persist query tabs as individual `.sql` files on disk, alongside searchable query history (up to 1,000 entries).

### Results Grid, JSON Viewer & Inline Editing
- **Virtualized Results Grid**: Smoothly handles large result sets with client-side or server-side column sorting and quick table browsing.
- **JSON Result View**: Switch between Table and syntax-highlighted formatted JSON views with word-wrap toggle and one-click clipboard copy.
- **Inline Table Editing**: Edit cells (`F2` / `Enter` / double-click), insert rows, or mark rows for deletion with primary-key validation, staged change highlights, and a SQL preview confirmation dialog before committing.
- **Flexible Export**: Export query results to **CSV** (configurable separator, optional text-column quoting, and `UTF-8`, `UTF-8 BOM`, `ISO-8859-1`, `Windows-1252`, or `UTF-16 LE` encodings), **JSON**, or SQL `INSERT` statements.

### Connections, Safety & Security
- **Environment Tags**: Label connections as `Development`, `Staging`, `Production`, or `Custom` (with custom hex accent colors) to keep environments visually distinct.
- **Access Modes**:
  - `Read-Only` — blocks all write and DDL statements.
  - `Read/Write Safe` — requires explicit confirmation before destructive SQL (DDL statements or `UPDATE` / `DELETE` without a `WHERE` clause).
  - `Full` — executes statements without safety prompts.
- **Credential Protection & SSL**: Supports SSL connections, optional per-session password prompts, and encrypted credential storage using Windows DPAPI (`CurrentUser`) on Windows and AES-GCM on macOS/Linux.
- **Sample Demo Database**: Generate a populated SQLite e-commerce sample database (`categories`, `customers`, `products`, `orders`, `order_items`, and `v_order_summary`) in one click to test queries, joins, plans, and inline editing.
- **Quick SQLite File Opening & Drag-and-Drop**: Open `.sqlite`, `.sqlite3`, `.db`, and `.db3` files directly via `Ctrl+O`, drag-and-drop onto the window, or from your OS File Explorer (with optional per-user Windows Explorer registration in Settings and single-instance window reuse).

### Backup, Restore & Copy
- **Unified Transfer Workflows**: Run full or table-scoped **Backup**, **Restore**, and **Copy Database** operations between connections and servers.
- **Transfer Methods**: Choose `Auto`, `Native CLI`, or `Built-in C#` transfer engines.
- **Supported Formats**: Plain `.sql`, gzipped `.sql.gz`, PostgreSQL custom archive `.dump`, and SQLite binary backups, with configurable CLI tool paths (`pg_dump`, `pg_restore`, `psql`, `mysqldump` / `mariadb-dump`, `mysql` / `mariadb`) in Settings.

### Themes & Performance
- **5 Built-in Themes**: `Dark`, `Light`, `Tokyo Night`, `Catppuccin Mocha`, and `Gruvbox Dark`.
- **Customizable Typography**: Independent font family and font size controls for the SQL Editor, JSON Editor, and Results Grid.
- **Low-Memory Footprint**: NativeAOT release configuration, capped Skia GPU resource cache, and an optional Low-Memory Software Renderer mode on Windows.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl+Enter` / `F5` | Execute statement at caret or selection |
| `Ctrl+Shift+Enter` | Execute all statements in tab |
| `Ctrl+Space` / `.` | Trigger SQL autocomplete |
| `Ctrl+E` | Show query execution plan (`EXPLAIN`) |
| `Ctrl+Shift+F` | Format SQL |
| `F2` / `Enter` / Double-click | Edit cell in editable results grid |
| `Ctrl+O` | Open SQLite database file |
| `Ctrl+B` | Toggle sidebar |
| `Ctrl+,` | Open / close Settings |
| `Esc` | Close Settings or cancel inline tab rename |

---

## Getting Started

### Prerequisites
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- *(Optional)* Database CLI tools (`pg_dump`, `pg_restore`, `psql`, `mysqldump`/`mariadb-dump`, `mysql`/`mariadb`) if you want to use Native CLI backup/restore/copy modes.
- *(Optional)* Platform C++ build tools (e.g., Visual Studio C++ workload on Windows, Clang/Xcode on macOS, or `clang`/`zlib` on Linux) when publishing with NativeAOT.

### Clone, Run & Test

```bash
git clone https://github.com/fredericoregateiro/db-sharper.git
cd db-sharper

# Run the desktop application
dotnet run --project db-sharper/db-sharper.csproj

# Run the unit test suite
dotnet test db-sharper.slnx
```

### Publish (NativeAOT)

`db-sharper/db-sharper.csproj` enables `PublishAot` by default for `Release` builds:

```bash
dotnet publish db-sharper/db-sharper.csproj -c Release
```

### Build Installers

```bash
# Branded Windows NSIS installer (uses db-sharper/db-sharper.parcel + Parcel's bundled makensis.exe)
pwsh -File scripts/build-installer.ps1

# Local unsigned Windows installer build (skips Authenticode signing)
pwsh -File scripts/build-installer.ps1 -SkipSigning

# Cross-platform packages via Avalonia Parcel (macOS DMG / Linux DEB)
parcel pack db-sharper/db-sharper.parcel -r osx-arm64 -p dmg
parcel pack db-sharper/db-sharper.parcel -r linux-x64 -p deb

# Optional: regenerate installer bitmap/TIFF branding assets (requires Python + Pillow)
python installer/generate-assets.py
```

---

## Project Structure

```text
db-sharper/
├── db-sharper.slnx          # Solution file
├── LICENSE.txt              # Apache-2.0 license
├── db-sharper/              # Avalonia UI desktop application
│   ├── Assets/              # Application icons
│   ├── Controls/            # SQL editor, run gutter, JSON viewer, virtualized result grid
│   ├── Styles/              # Shared Avalonia styles
│   ├── Theming/             # Theme palettes and font helpers
│   ├── ViewModels/          # MVVM view models
│   └── Views/               # Settings and modal dialogs
├── DbSharper.Core/          # Core library (AOT-compatible)
│   ├── Export/              # CSV and JSON exporters
│   ├── Models/              # Connections, schemas, queries, edits, sessions, settings
│   ├── Providers/           # SQLite, PostgreSQL, MySQL/MariaDB providers & plan parser
│   ├── Sql/                 # Autocomplete, formatting, safety analyzer, edit generator
│   ├── Storage/             # Local JSON storage, .sql script store, DPAPI/AES-GCM secrets
│   └── Transfer/            # Backup, restore, and database copy engines
└── DbSharper.Tests/         # xUnit test suite
```

---

## Tech Stack

- **.NET 11** (`net11.0`, NativeAOT compatible)
- **Avalonia UI 12** (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent2`)
- **AvaloniaEdit 12** (`Avalonia.AvaloniaEdit`)
- **CommunityToolkit.Mvvm**
- **Microsoft.Data.Sqlite**, **Npgsql**, **MySqlConnector**
- **xUnit**

---

## License

Licensed under the [Apache License 2.0](LICENSE.txt).
