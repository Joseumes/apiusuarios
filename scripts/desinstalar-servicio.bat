@echo off
REM ============================================================
REM  Detiene y elimina el servicio de Windows ApiBioStarPura.
REM  Ejecutar como ADMINISTRADOR.
REM ============================================================
setlocal
net session >nul 2>&1
if errorlevel 1 (
  echo [ERROR] Este script necesita permisos de Administrador.
  pause
  exit /b 1
)

echo Deteniendo el servicio...
sc stop ApiBioStarPura >nul 2>&1
timeout /t 3 /nobreak >nul
sc delete ApiBioStarPura >nul 2>&1

echo.
echo [OK] Servicio eliminado. La carpeta despliegue queda intacta
echo      (datos-locales.db y appsettings.json se conservan).
pause
