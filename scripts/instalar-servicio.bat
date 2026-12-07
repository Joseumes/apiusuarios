@echo off
REM ============================================================
REM  Instala ApiBioStarPura como SERVICIO DE WINDOWS.
REM  Ejecutar como ADMINISTRADOR DESPUES de publicar.
REM ============================================================
setlocal
net session >nul 2>&1
if errorlevel 1 (
  echo [ERROR] Este script necesita permisos de Administrador.
  echo         Clic derecho sobre el archivo y elije "Ejecutar como administrador".
  pause
  exit /b 1
)

set RUTA=%~dp0..\despliegue
set EXE=%RUTA%\ApiBioStarPura.exe

if not exist "%EXE%" (
  echo [ERROR] No existe %EXE%
  echo         Primero ejecuta scripts\publicar.bat
  pause
  exit /b 1
)

sc stop ApiBioStarPura >nul 2>&1
sc delete ApiBioStarPura >nul 2>&1

sc create ApiBioStarPura binPath= "%EXE%" start= auto DisplayName= "API BioStar Pura (usuarios)"
if errorlevel 1 (
  echo [ERROR] No se pudo crear el servicio.
  pause
  exit /b 1
)
sc description ApiBioStarPura "API de red local (puerto 5090) para administrar usuarios y marcaciones de BioStar 2. Solo JSON, sin interfaz visual."
sc failure ApiBioStarPura reset= 86400 actions= restart/10000/restart/30000/restart/60000

echo Iniciando el servicio...
sc start ApiBioStarPura

echo.
echo [OK] Servicio instalado e iniciado.
echo      Prueba:  Invoke-RestMethod http://127.0.0.1:5090/api/v1/salud
pause
