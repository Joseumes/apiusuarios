# ==============================================================================
#  DIAGNOSTICO DE CONECTIVIDAD - API BioStar Pura
#  Ejecutar en el SERVIDOR donde corre la API (172.17.0.100)
#  Como Administrador (PowerShell)
# ==============================================================================

Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  DIAGNOSTICO DE RED - API BioStar Pura        " -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host ""

# 1. Interfaces de red y direcciones IP
Write-Host "--- 1. INTERFACES DE RED Y IP ---" -ForegroundColor Yellow
Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.InterfaceAlias -notlike "*Loopback*" } | 
    Select-Object InterfaceAlias, IPAddress, PrefixLength, AddressFamily, ConnectionState |
    Format-Table -AutoSize

Write-Host ""

# 2. ¿Está escuchando el puerto 5090? ¿En qué IPs?
Write-Host "--- 2. PUERTO 5090 ESCUCHANDO ---" -ForegroundColor Yellow
Get-NetTCPConnection -LocalPort 5090 -State Listen | Select-Object LocalAddress, LocalPort, State, OwningProcess | Format-Table -AutoSize

if (-not (Get-NetTCPConnection -LocalPort 5090 -State Listen -ErrorAction SilentlyContinue)) {
    Write-Host "  [ADVERTENCIA] Ninguna aplicacion escucha en el puerto 5090. ¿Esta corriendo la API?" -ForegroundColor Red
}

Write-Host ""

# 3. Reglas de firewall para el puerto 5090
Write-Host "--- 3. REGLAS DE FIREWALL PUERTO 5090 ---" -ForegroundColor Yellow
Get-NetFirewallRule | Where-Object { $_.LocalPort -eq "5090" } | 
    Select-Object DisplayName, Enabled, Direction, Action, Profile, LocalPort, RemoteAddress | 
    Format-Table -AutoSize

if (-not (Get-NetFirewallRule | Where-Object { $_.LocalPort -eq "5090" })) {
    Write-Host "  [ADVERTENCIA] No hay reglas de firewall para el puerto 5090." -ForegroundColor Red
}

Write-Host ""

# 4. ¿Se puede acceder desde la misma maquina (localhost)?
Write-Host "--- 4. PRUEBA LOCAL (127.0.0.1) ---" -ForegroundColor Yellow
try {
    $r = Invoke-RestMethod -Uri "http://127.0.0.1:5090/api/v1/salud" -Method Get -TimeoutSec 5 -ErrorAction Stop
    Write-Host "  [OK] Responde desde localhost: $($r.estado)" -ForegroundColor Green
} catch {
    Write-Host "  [ERROR] No responde desde localhost: $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host ""

# 5. ¿Se puede acceder por la IP 172.17.0.100?
Write-Host "--- 5. PRUEBA IP 172.17.0.100 ---" -ForegroundColor Yellow
try {
    $r = Invoke-RestMethod -Uri "http://172.17.0.100:5090/api/v1/salud" -Method Get -TimeoutSec 5 -ErrorAction Stop
    Write-Host "  [OK] Responde desde 172.17.0.100: $($r.estado)" -ForegroundColor Green
} catch {
    Write-Host "  [ERROR] No responde desde 172.17.0.100: $($_.Exception.Message)" -ForegroundColor Red
}

Write-Host ""

# 6. ¿Existen interfaces 192.168.x?
Write-Host "--- 6. INTERFACES 192.168.x ---" -ForegroundColor Yellow
$ips192 = Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -like "192.168.*" }
if ($ips192) {
    $ips192 | Select-Object InterfaceAlias, IPAddress, PrefixLength | Format-Table -AutoSize
} else {
    Write-Host "  No hay interfaces con IP 192.168.x en esta maquina." -ForegroundColor Gray
}

Write-Host ""
Write-Host "==============================================" -ForegroundColor Cyan
Write-Host "  Fin del diagnostico                          " -ForegroundColor Cyan
Write-Host "==============================================" -ForegroundColor Cyan
