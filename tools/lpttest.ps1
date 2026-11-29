<#
  lpttest.ps1 - tests the wiring of the LPTUSB adapter
  WITHOUT a cartridge connected!

  Start:  right-click > "Run with PowerShell"
     or:  powershell -ExecutionPolicy Bypass -File lpttest.ps1 [-Port COM5]
#>
param([string]$Port = "auto")

$ErrorActionPreference = "Stop"

# keep the window open on an error, so the message can be read
trap {
    Write-Host ""
    Write-Host ("ERROR: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host $_.InvocationInfo.PositionMessage
    Read-Host "Press Enter to close"
    exit 1
}

function Open-Adapter([string]$name) {
    $sp = New-Object System.IO.Ports.SerialPort $name, 115200
    $sp.DtrEnable = $true
    $sp.RtsEnable = $true
    $sp.ReadTimeout = 400
    $sp.WriteTimeout = 1000
    try { $sp.Open() } catch { return $null }
    Start-Sleep -Milliseconds 50
    for ($i = 0; $i -lt 3; $i++) {
        try {
            $sp.DiscardInBuffer()
            $sp.Write("?")
            $line = $sp.ReadLine()
            if ($line -like "*LPTUSB*") { return $sp }
        } catch { }
    }
    $sp.Close()
    return $null
}

function Write-Reg([int]$reg, [int]$val) { $script:sp.Write([byte[]](0x57, $reg, $val), 0, 3) }
function Read-Reg([int]$reg) {
    $script:sp.Write([byte[]](0x52, $reg), 0, 2)
    return $script:sp.ReadByte()
}

# --- connect ---
$sp = $null
if ($Port -eq "auto") {
    foreach ($p in [System.IO.Ports.SerialPort]::GetPortNames()) {
        Write-Host "Trying $p ..."
        $sp = Open-Adapter $p
        if ($sp) { break }
    }
} else {
    $sp = Open-Adapter $Port
}
if (-not $sp) {
    Write-Host "Adapter not found. Is the firmware flashed and the Pro Micro connected?" -ForegroundColor Red
    Read-Host "Press Enter to close"
    exit 1
}
Write-Host ("Connected to " + $sp.PortName) -ForegroundColor Green
$sp.Write("Z")

function Test-Data {
    Write-Host ""
    Write-Host "DATA LINES: measure with a multimeter between the given DB25 pin and GND (pin 25)."
    Write-Host "That pin should be ~5 V, all other data pins ~0 V."
    Write-Reg 2 0x04   # data as output
    for ($bit = 0; $bit -lt 5; $bit++) {
        Write-Reg 0 (1 -shl $bit)
        Read-Host ("  D{0} high -> DB25 pin {1} should be 5 V. Enter for next" -f $bit, ($bit + 2))
    }
    Write-Reg 0 0xFF
    Read-Host "  Data pins 2-6 high. Enter"
    Write-Reg 0 0x00
    Read-Host "  Data pins 2-6 low. Enter"
}

function Test-Status {
    Write-Host ""
    Write-Host "STATUS LINES: connect a DB25 pin to GND (pin 18-25) with a wire"
    Write-Host "and check that the right value changes. Press a key to stop."
    Write-Host "(open = 1, to GND = 0; lines that are not connected show their fixed value)"
    Write-Host ""
    while (-not [Console]::KeyAvailable) {
        $s = Read-Reg 1
        $ack  = ($s -shr 6) -band 1
        $busy = 1 - (($s -shr 7) -band 1)
        $pe   = ($s -shr 5) -band 1
        $slct = ($s -shr 4) -band 1
        $err  = ($s -shr 3) -band 1
        $txt = "  pin10 ACK={0}  pin11 BUSY={1}  pin12 PE={2}  pin13 SLCT={3}  pin15 ERR={4}   (status=0x{5:X2})   " -f $ack, $busy, $pe, $slct, $err, $s
        Write-Host -NoNewline ("`r" + $txt)
        Start-Sleep -Milliseconds 100
    }
    [void][Console]::ReadKey($true)
    Write-Host ""
}

function Test-DataIn {
    Write-Host ""
    Write-Host "READ DATA (bidirectional): the data pins become inputs with pull-up."
    Write-Host "Connect a data pin (2-9) to GND and see which bit becomes 0. Key = stop."
    Write-Reg 2 0x24   # bit5 = data as input
    while (-not [Console]::KeyAvailable) {
        $d = Read-Reg 0
        $bits = [Convert]::ToString($d, 2).PadLeft(8, '0')
        Write-Host -NoNewline ("`r  D7..D0 = {0}  (0x{1:X2})   " -f $bits, $d)
        Start-Sleep -Milliseconds 100
    }
    [void][Console]::ReadKey($true)
    Write-Reg 2 0x04   # back to output
    Write-Host ""
}

function Test-Speed {
    Write-Host ""
    Write-Host "SPEED TEST: reading the status 2000 times..."
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    for ($i = 0; $i -lt 2000; $i++) { [void](Read-Reg 1) }
    $sw.Stop()
    $us = $sw.Elapsed.TotalMilliseconds * 1000 / 2000
    Write-Host ("  {0:N0} microseconds per read" -f $us)
}

while ($true) {
    Write-Host ""
    Write-Host "=== LPTUSB test (do NOT connect a cartridge!) ==="
    Write-Host " 1  Data lines as output (multimeter)"
    Write-Host " 2  Watch status lines live"
    Write-Host " 3  Watch data lines as input live"
    Write-Host " 4  Speed test"
    Write-Host " q  Quit"
    $c = Read-Host "Choice"
    switch ($c) {
        "1" { Test-Data }
        "2" { Test-Status }
        "3" { Test-DataIn }
        "4" { Test-Speed }
        "q" { $sp.Write("Z"); $sp.Close(); exit 0 }
    }
}
