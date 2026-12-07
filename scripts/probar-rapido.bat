@echo off
REM ============================================================
REM  Corre la API en una ventana de consola para pruebas rapidas.
REM  Usa la carpeta publicada si existe; si no, corre con dotnet.
REM ============================================================
setlocal
set EXE=%~dp0..\despliegue\ApiBioStarPura.exe
if exist "%EXE%" (
  echo Corriendo desde despliegue\ ...  CTRL+C para detener
  "%EXE%"
) else (
  echo No hay carpeta despliegue; corriendo con dotnet desde codigo\ ...
  cd /d "%~dp0..\codigo"
  dotnet run -c Release
)
