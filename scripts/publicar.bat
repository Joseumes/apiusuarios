@echo off
REM ============================================================
REM  Publica ApiBioStarPura como carpeta autocontenida en
REM  ..\despliegue  (no requiere dotnet en la maquina destino)
REM
REM  IMPORTANTE: Este script necesita el SDK de .NET 8 instalado
REM  en la computadora donde se ejecuta. Si en la maquina de
REM  BioStar no tienes dotnet, ejecuta este script AQUI (en la
REM  maquina de desarrollo) y despues copia la carpeta
REM  "despliegue" completa a la maquina de BioStar.
REM ============================================================
setlocal
cd /d "%~dp0..\codigo"

where dotnet >nul 2>&1
if errorlevel 1 (
  echo [ERROR] No se encontro el comando 'dotnet'.
  echo         Instala el SDK de .NET 8 o ejecuta este script desde
  echo         otra maquina que tenga dotnet instalado.
  echo         Una vez publicado, copia la carpeta 'despliegue' a
  echo         la maquina de BioStar y ejecuta instalar-servicio.bat
  echo         como administrador.
  pause
  exit /b 1
)

echo Compilando y publicando en modo Release (win-x64)...
dotnet publish -c Release -r win-x64 --self-contained true -o ..\despliegue
if errorlevel 1 (
  echo.
  echo [ERROR] La publicacion fallo. Revisa los mensajes de arriba.
  pause
  exit /b 1
)

echo.
echo [OK] Publicado en: %~dp0..\despliegue
echo      Ejecutable: ApiBioStarPura.exe
echo      (Copie esta carpeta completa a la maquina de BioStar)
pause
