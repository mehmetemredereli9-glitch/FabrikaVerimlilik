@echo off
rem ERP demosu: sahte ERP ve uygulama (ERP gonderimi acik) iki ayri pencerede acilir.
cd /d "%~dp0"
start "Sahte ERP" cmd /k dotnet run --project tools\ErpSimulator
timeout /t 5 /nobreak >nul
start "FabrikaVerimlilik (ERP acik)" cmd /k dotnet run --urls "http://0.0.0.0:5277" -- --Erp:Enabled=true
