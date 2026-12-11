<#
  Banco de pruebas de la IA de Señal, de un solo comando.

  Uso normal (compila, corre todos los escenarios con 3 semillas y compara con la corrida anterior):
      .\Tools\banco-ia.ps1

  Opciones:
      -Semillas 5            cuántas semillas (más = resultados más confiables, más lento)
      -Partidas 3            partidas libres por semilla
      -SinCompilar           reusa la última compilación
      -Escenarios armario,busqueda   corre sólo esos (por defecto todos)
      -Saltear sirena        saltea escenarios (por ejemplo si se sacan las sirenas)
      -Cfg "creatureWanderSpeed=2.2,hearingThreshold=0.05"   prueba una variante de SenalConfig
      -Minutos 10            tope de duración de cada partida libre (minutos de juego)
      -Barrido               prueba todas las variantes de Tools\variantes-ia.txt y las rankea por ritmo

  Resultados en Builds\Logs\banco\: un reporte por corrida, ultima.json (para comparar) e historial.csv.
#>
param(
    [int]$Semillas = 3,
    [int]$Partidas = 3,
    [switch]$SinCompilar,
    [string]$Escenarios = "todos",
    [string]$Saltear = "",
    [string]$Cfg = "",
    [double]$Velocidad = 8,
    [double]$Minutos = 10,
    [switch]$Barrido,
    [int]$PrimeraSemilla = 1
)
$ErrorActionPreference = "Stop"
$repo   = Split-Path -Parent $PSScriptRoot
$unity  = "C:\Program Files\Unity\Hub\Editor\6000.7.0f1\Editor\Unity.exe"
$work   = Join-Path $env:TEMP "senal-banco"
$exe    = Join-Path $work "build\Senal.exe"
$outDir = Join-Path $repo "Builds\Logs\banco"
New-Item -ItemType Directory -Force $outDir, $work | Out-Null
$stamp  = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
$inv    = [System.Globalization.CultureInfo]::InvariantCulture

# ---------------- qué es "buen ritmo" (editable) ----------------
# Cada métrica tiene una banda ideal [min, max] y un ancho de tolerancia: dentro de la banda vale 1,
# afuera va bajando hasta 0 a una distancia igual al ancho. Las marcadas con escala se estiran con el
# tamaño del mapa (en un mapa el doble de ancho es normal tardar más en cruzarse con la criatura).
# OJO: estas bandas miden partidas de bots; el ritmo "bueno" de verdad hay que validarlo con humanos.
$script:EscalaMapa = 1.0
$Bandas = [ordered]@{
    "primer_contacto_s"         = @{ min = 35;  max = 90;  ancho = 60;  desc = "primer contacto (s)"; escala = $true }
    "persecucion_prom_s"        = @{ min = 4;   max = 15;  ancho = 10;  desc = "persecución promedio (s)" }
    "persecucion_max_s"         = @{ min = 0;   max = 40;  ancho = 30;  desc = "persecución más larga (s)" }
    "respiros_por_partida"      = @{ min = 1;   max = 4;   ancho = 1;   desc = "respiros por partida" }
    "capturas_por_partida"      = @{ min = 0.7; max = 2.2; ancho = 1;   desc = "capturas por partida (de 3)" }
    "presion_max_jugador"       = @{ min = 0;   max = 0.6; ancho = 0.4; desc = "presión del más castigado" }
    "partidas_con_contacto"     = @{ min = 1;   max = 1;   ancho = 0.5; desc = "partidas con contacto" }
    "criatura_trabada"          = @{ min = 0;   max = 0;   ancho = 3;   desc = "veces que se trabó" }
    "duracion_prom_s"           = @{ min = 240; max = 600; ancho = 180; desc = "duración de la partida (s)"; escala = $true }
    "ganadas_pct"               = @{ min = 0.3; max = 0.7; ancho = 0.3; desc = "partidas ganadas" }
}

function Get-BandScore([string]$k, [double]$v) {
    $b = $Bandas[$k]
    if ($null -eq $b -or $v -lt -0.5) { return $null }
    $f = if ($b.escala) { $script:EscalaMapa } else { 1.0 }
    $min = $b.min * $f; $max = $b.max * $f; $ancho = $b.ancho * $f
    if ($v -ge $min -and $v -le $max) { return 1.0 }
    $d = if ($v -lt $min) { $min - $v } else { $v - $max }
    return [Math]::Max(0.0, 1.0 - $d / $ancho)
}

function Build-Game {
    Write-Host "Compilando..." -ForegroundColor Cyan
    if (Test-Path (Join-Path $work "build")) { Remove-Item -Recurse -Force (Join-Path $work "build") }
    $log = Join-Path $work "build.log"
    & $unity -batchmode -quit -projectPath $repo -buildTarget win64 -buildWindows64Player $exe -logFile $log | Out-Null
    $errs = Select-String -Path $log -Pattern "error CS" | Select-Object -Unique -First 10
    if ($errs -or -not (Select-String -Path $log -Pattern "Build Finished, Result: Success" -Quiet)) {
        $errs | ForEach-Object { Write-Host $_.Line -ForegroundColor Red }
        throw "La compilación falló (ver $log)."
    }
    Write-Host "Compilado." -ForegroundColor Green
}

# Corre el banco con varias semillas (una por vez: comparten el puerto de red) y junta los resultados.
function Invoke-Bench([string]$cfg, [string]$scen, [string]$label) {
    $results = @{}; $metrics = @{}; $reports = @()
    for ($i = 0; $i -lt $Semillas; $i++) {
        $seed = $PrimeraSemilla + $i * 100
        Write-Host ("  [{0}] semilla {1} ({2}/{3})..." -f $label, $seed, ($i + 1), $Semillas)
        $sum = Join-Path $work "resumen_$seed.txt"; Remove-Item $sum -ErrorAction SilentlyContinue
        $argList = @("-batchmode","-nographics","-senal-host","-senal-aitest","-seed",$seed,"-runs",$Partidas,"-minutes",$Minutos.ToString($inv),
                  "-scenario",$scen,"-speed",$Velocidad.ToString($inv),"-summary",$sum,"-logFile",(Join-Path $work "juego_$seed.log"))
        if ($Saltear) { $argList += @("-skip", $Saltear) }
        if ($cfg)     { $argList += @("-cfg", $cfg) }
        $p = Start-Process $exe -ArgumentList $argList -PassThru
        if (-not $p.WaitForExit(900000)) { Stop-Process -Id $p.Id -Force; Write-Host "    se colgó: la corto" -ForegroundColor Red; continue }
        if (-not (Test-Path $sum)) { Write-Host "    no dejó resumen (ver juego_$seed.log)" -ForegroundColor Red; continue }
        foreach ($line in Get-Content $sum -Encoding UTF8) {
            $kv = $line -split "=", 2
            if ($kv[0] -like "result.*") {
                $n = $kv[0].Substring(7)
                if (-not $results.ContainsKey($n)) { $results[$n] = @{ pass = 0; fail = 0; na = 0 } }
                $results[$n][$kv[1]]++
            } elseif ($kv[0] -like "metric.*") {
                $n = $kv[0].Substring(7)
                if (-not $metrics.ContainsKey($n)) { $metrics[$n] = @() }
                $v = [double]::Parse($kv[1], $inv)
                if ($v -ge 0) { $metrics[$n] += $v }
            }
        }
        $rep = Get-ChildItem (Join-Path (Split-Path $exe) "Logs") -Filter "pruebas_ia_*.txt" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($rep) {
            $det = Join-Path $outDir "detalle_$stamp"
            New-Item -ItemType Directory -Force $det | Out-Null
            $dest = Join-Path $det ("{0}_semilla{1}.txt" -f ($label -replace '[^\w]+', '_'), $seed)
            Copy-Item $rep.FullName $dest -Force
            $reports += $dest
        }
    }
    $avg = [ordered]@{}
    foreach ($k in $metrics.Keys | Sort-Object) { if ($metrics[$k].Count -gt 0) { $avg[$k] = ($metrics[$k] | Measure-Object -Average).Average } }
    if ($avg.Contains("escala_mapa")) { $script:EscalaMapa = $avg["escala_mapa"] }
    $scores = @()
    foreach ($k in $Bandas.Keys) { if ($avg.Contains($k)) { $s = Get-BandScore $k $avg[$k]; if ($null -ne $s) { $scores += $s } } }
    $passTotal = ($results.Values | ForEach-Object { $_.pass } | Measure-Object -Sum).Sum
    $judged    = ($results.Values | ForEach-Object { $_.pass + $_.fail } | Measure-Object -Sum).Sum
    [pscustomobject]@{
        label   = $label; cfg = $cfg
        results = $results; metrics = $avg; reports = $reports
        ritmo   = if ($scores.Count) { [Math]::Round(100 * ($scores | Measure-Object -Average).Average, 1) } else { 0 }
        aprobados = if ($judged) { [Math]::Round(100.0 * $passTotal / $judged, 1) } else { 0 }
    }
}

function Format-Result($r) {
    $o = @()
    $o += "Escenarios (aprobados / juzgados en $Semillas semillas):"
    foreach ($n in $r.results.Keys | Sort-Object) {
        $x = $r.results[$n]; $j = $x.pass + $x.fail
        $mark = if ($j -eq 0) { "N/A  " } elseif ($x.pass -eq $j) { "OK   " } elseif ($x.pass -ge $j / 2) { "FLOJO" } else { "FALLA" }
        $o += ("  {0} {1}: {2}/{3}" -f $mark, $n, $x.pass, $j)
    }
    $o += "Ritmo de las partidas libres (promedio):"
    foreach ($k in $r.metrics.Keys) {
        $b = $Bandas[$k]; $s = Get-BandScore $k $r.metrics[$k]
        $f = if ($b -and $b.escala) { $script:EscalaMapa } else { 1.0 }
        $extra = if ($b) { "   ideal {0:0.##}-{1:0.##} -> {2}" -f ($b.min * $f), ($b.max * $f), $(if ($s -eq 1) { "bien" } else { "fuera ({0:P0})" -f $s }) } else { "" }
        $o += ("  {0,-28} {1,8:0.##}{2}" -f $k, $r.metrics[$k], $extra)
    }
    $o += ("Puntaje de ritmo: {0}/100 · escenarios aprobados: {1}%" -f $r.ritmo, $r.aprobados)
    return $o
}

if (-not $SinCompilar) { Build-Game } elseif (-not (Test-Path $exe)) { Build-Game }

if ($Barrido) {
    $varFile = Join-Path $PSScriptRoot "variantes-ia.txt"
    $variants = @(@{ name = "actual"; cfg = $Cfg })
    foreach ($l in Get-Content $varFile -Encoding UTF8) {
        $l = $l.Trim(); if (-not $l -or $l.StartsWith("#")) { continue }
        $p = $l -split "\|", 2
        $variants += @{ name = $p[0].Trim(); cfg = (($Cfg, $p[1].Trim()) | Where-Object { $_ }) -join "," }
    }
    Write-Host "Barrido: $($variants.Count) variantes x $Semillas semillas (sólo partidas libres)" -ForegroundColor Cyan
    $all = foreach ($v in $variants) { Invoke-Bench $v.cfg "partida" $v.name }
    $rank = $all | Sort-Object ritmo -Descending
    $txt = @("BARRIDO DE PARÁMETROS · $stamp · $Semillas semillas x $Partidas partidas", ("=" * 90))
    $pos = 1
    foreach ($r in $rank) {
        $txt += ""
        $txt += ("#{0}  {1}  ·  ritmo {2}/100  ·  {3}" -f $pos, $r.label, $r.ritmo, $(if ($r.cfg) { $r.cfg } else { "(config actual)" }))
        $txt += Format-Result $r | Where-Object { $_ -notlike "Escenarios*" -and $_ -notlike "  OK*" -and $_ -notlike "  N/A*" }
        $pos++
    }
    $file = Join-Path $outDir "barrido_$stamp.txt"
    $txt | Set-Content -Path $file -Encoding UTF8
    $txt | ForEach-Object { Write-Host $_ }
    Write-Host "`nReporte del barrido: $file" -ForegroundColor Green
    return
}

$r = Invoke-Bench $Cfg $Escenarios "corrida"
$txt = @(("BANCO DE PRUEBAS DE LA IA · $stamp · $Semillas semillas · $Partidas partidas libres por semilla" + $(if ($Cfg) { " · variante: $Cfg" } else { "" })), ("=" * 90))
$txt += Format-Result $r

# ---------------- comparación con la corrida anterior ----------------
$lastFile = Join-Path $outDir "ultima.json"
$worse = @(); $better = @()
if (Test-Path $lastFile) {
    $prev = Get-Content $lastFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $txt += ""; $txt += "Comparado con la corrida anterior ($($prev.stamp)):"
    foreach ($n in $r.results.Keys) {
        $x = $r.results[$n]; $j = $x.pass + $x.fail
        $px = $prev.results.$n
        if ($null -eq $px -or $j -eq 0) { continue }
        $pj = $px.pass + $px.fail; if ($pj -eq 0) { continue }
        $now = $x.pass / $j; $before = $px.pass / $pj
        if ($now -lt $before - 0.01) { $worse += ("  EMPEORÓ  {0}: {1:P0} -> {2:P0}" -f $n, $before, $now) }
        elseif ($now -gt $before + 0.01) { $better += ("  MEJORÓ   {0}: {1:P0} -> {2:P0}" -f $n, $before, $now) }
    }
    foreach ($k in $Bandas.Keys) {
        if (-not $r.metrics.Contains($k) -or $null -eq $prev.metrics.$k) { continue }
        $sNow = Get-BandScore $k $r.metrics[$k]; $sBefore = Get-BandScore $k ([double]$prev.metrics.$k)
        if ($null -eq $sNow -or $null -eq $sBefore) { continue }
        if ($sNow -lt $sBefore - 0.15) { $worse += ("  EMPEORÓ  {0}: {1:0.##} -> {2:0.##}" -f $Bandas[$k].desc, [double]$prev.metrics.$k, $r.metrics[$k]) }
        elseif ($sNow -gt $sBefore + 0.15) { $better += ("  MEJORÓ   {0}: {1:0.##} -> {2:0.##}" -f $Bandas[$k].desc, [double]$prev.metrics.$k, $r.metrics[$k]) }
    }
    $txt += ("  puntaje de ritmo {0} -> {1} · escenarios aprobados {2}% -> {3}%" -f $prev.ritmo, $r.ritmo, $prev.aprobados, $r.aprobados)
    if ($worse.Count -eq 0 -and $better.Count -eq 0) { $txt += "  sin cambios importantes" }
    $txt += $worse; $txt += $better
} else { $txt += ""; $txt += "(Primera corrida: la próxima se va a comparar contra esta.)" }
$txt += ""; $txt += "Reportes detallados por semilla:"; $txt += $r.reports | ForEach-Object { "  $_" }

$file = Join-Path $outDir "banco_$stamp.txt"
$txt | Set-Content -Path $file -Encoding UTF8
@{ stamp = $stamp; cfg = $Cfg; results = $r.results; metrics = $r.metrics; ritmo = $r.ritmo; aprobados = $r.aprobados } |
    ConvertTo-Json -Depth 5 | Set-Content -Path $lastFile -Encoding UTF8
$hist = Join-Path $outDir "historial.csv"
if (-not (Test-Path $hist)) { "fecha;variante;semillas;aprobados_pct;ritmo;empeoro" | Set-Content $hist -Encoding UTF8 }
("{0};{1};{2};{3};{4};{5}" -f $stamp, $Cfg, $Semillas, $r.aprobados, $r.ritmo, $worse.Count) | Add-Content $hist -Encoding UTF8

$txt | ForEach-Object { if ($_ -like "*EMPEORÓ*" -or $_ -like "*FALLA*") { Write-Host $_ -ForegroundColor Red } else { Write-Host $_ } }
Write-Host "`nReporte: $file" -ForegroundColor Green
if ($worse.Count -gt 0) { exit 2 }
