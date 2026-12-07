# ==============================================================================
#  MONITOR DE PUERTOS - API BioStar Pura
#  Ejecutar en el SERVIDOR como Administrador
#  Verifica si los puertos 5090 y 5080 están escuchando
#  y qué IPs remotas están haciendo peticiones
# ==============================================================================

param(
    [int]$Segundos = 10      # Tiempo de monitoreo continuo en segundos
)

function Mostrar-EstadoPuerto($puerto) {
    Write-Host "`n==============================================" -ForegroundColor Cyan
    Write-Host "  PUERTO $puerto" -ForegroundColor Cyan
    Write-Host "==============================================" -ForegroundColor Cyan

    # --- Está escuchando? ---
    $escuchando = Get-NetTCPConnection -LocalPort $puerto -State Listen -ErrorAction SilentlyContinue
    if ($escuchando) {
        Write-Host "  [ESCUCHANDO]" -ForegroundColor Green
        $escuchando | Select-Object LocalAddress, LocalPort, State,
            @{N="Proceso";E={(Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName}} |
            Format-Table -AutoSize
    } else {
        Write-Host "  [NO ESCUCHANDO] Ninguna aplicación escucha en el puerto $puerto" -ForegroundColor Red
    }

    # --- Conexiones activas (quién está conectado ahora) ---
    $activas = Get-NetTCPConnection -LocalPort $puerto -State Established -ErrorAction SilentlyContinue
    if ($activas) {
        Write-Host "  [CONEXIONES ACTIVAS - IPs que hacen peticiones]" -ForegroundColor Yellow
        $activas | Select-Object LocalAddress, LocalPort, RemoteAddress, RemotePort, State,
            @{N="Proceso";E={(Get-Process -Id $_.OwningProcess -ErrorAction SilentlyContinue).ProcessName}} |
            Format-Table -AutoSize
    } else {
        Write-Host "  Sin conexiones activas en este momento." -ForegroundColor Gray
    }
}

Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  MONITOR DE PUERTOS 5090 y 5080" -ForegroundColor Cyan
Write-Host "  Servidor: $env:COMPUTERNAME" -ForegroundColor Cyan
Write-Host "  Fecha: $(Get-Date)" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan

# Primera pasada inmediata
Mostrar-EstadoPuerto 5090
Mostrar-EstadoPuerto 5080

# Monitoreo continuo opcional
if ($Segundos -gt 0) {
    Write-Host "`nMonitoreando durante $Segundos segundos (actualiza cada 2 segundos)..." -ForegroundColor Gray
    $fin = (Get-Date).AddSeconds($Segundos)
    while ((Get-Date) -lt $fin) {
        Start-Sleep -Seconds 2
        Write-Host "`n--- Actualización: $(Get-Date -Format 'HH:mm:ss') ---" -ForegroundColor DarkGray
        Mostrar-EstadoPuerto 5090
        Mostrar-EstadoPuerto 5080
    }
}

Write-Host "`n==============================================" -ForegroundColor Cyan
Write-Host "  Fin del monitoreo" -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
