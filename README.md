# RescueDesk 0.2.0

Сборка и запуск
Откройте PowerShell в корневой папке RescueDesk.

dotnet build .\RescueDesk.App\RescueDesk.App.csproj -c Release

---

запуск

.\RescueDesk.App\bin\Release\net8.0-windows\RescueDesk.exe

---

Где хранятся отчёты
Каждый запуск создаёт отдельную папку:

%LOCALAPPDATA%\RescueDesk\Reports\
└── дата_время_идентификатор\
    ├── report.html
    ├── report.json
    └── journal.jsonl
