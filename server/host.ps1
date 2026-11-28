$ErrorActionPreference = "Stop"
$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::InputEncoding = $utf8
[Console]::OutputEncoding = $utf8

Add-Type -AssemblyName System.Windows.Forms
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public class ShortDeckShell {
  [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
  public static extern IntPtr ShellExecute(IntPtr hwnd, string operation, string file, string parameters, string directory, int show);
  [DllImport("user32.dll")]
  public static extern bool AllowSetForegroundWindow(int processId);
}
"@
Add-Type -ReferencedAssemblies System.Windows.Forms -TypeDefinition @"
using System;
using System.Windows.Forms;

public class Owner : IWin32Window {
  public IntPtr Handle { get; private set; }
  public Owner(IntPtr handle) { Handle = handle; }
}
"@

function Send-Reply([int]$id, [hashtable]$extra) {
  $payload = @{ id = $id; ok = $true }
  if ($extra) {
    foreach ($key in $extra.Keys) { $payload[$key] = $extra[$key] }
  }
  [Console]::Out.WriteLine(($payload | ConvertTo-Json -Compress))
  [Console]::Out.Flush()
}

function Get-Owner {
  $proc = Get-Process -Name ShortDeck -ErrorAction SilentlyContinue |
    Where-Object { $_.MainWindowHandle -ne [IntPtr]::Zero } |
    Select-Object -First 1
  if ($proc) { return [IntPtr]$proc.MainWindowHandle }
  return [IntPtr]::Zero
}

function Show-Pick($kind, [IntPtr]$owner) {
  if ($kind -eq "folder") {
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = "Folder"
    $result = if ($owner -ne [IntPtr]::Zero) { $dialog.ShowDialog((New-Object Owner $owner)) } else { $dialog.ShowDialog() }
    if ($result -ne [System.Windows.Forms.DialogResult]::OK) { return $null }
    return $dialog.SelectedPath
  }
  $dialog = New-Object System.Windows.Forms.OpenFileDialog
  $dialog.Filter = "All files|*.*"
  $dialog.CheckFileExists = $true
  $dialog.Multiselect = $true
  $result = if ($owner -ne [IntPtr]::Zero) { $dialog.ShowDialog((New-Object Owner $owner)) } else { $dialog.ShowDialog() }
  if ($result -ne [System.Windows.Forms.DialogResult]::OK) { return $null }
  return ,@($dialog.FileNames)
}

while ($true) {
  $line = [Console]::In.ReadLine()
  if ($null -eq $line) { break }
  if ($line.Trim() -eq "") { continue }
  try {
    $msg = $line | ConvertFrom-Json
    $id = [int]$msg.id
    switch ($msg.op) {
      "ping" { Send-Reply $id @{} }
      "pick" {
        $kind = "file"
        if ($msg.kind) { $kind = [string]$msg.kind }
        $picked = @(Show-Pick $kind (Get-Owner) | Where-Object { $_ })
        if ($picked.Count -eq 0) { Send-Reply $id @{ cancelled = $true } }
        else {
          $items = foreach ($entry in $picked) {
            $text = [string]$entry
            @{ path = $text; name = [IO.Path]::GetFileName($text) }
          }
          $first = @($items)[0]
          Send-Reply $id @{ path = $first.path; name = $first.name; paths = @($items) }
        }
      }
      "open" {
        $target = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String([string]$msg.path))
        if (-not (Test-Path -LiteralPath $target)) { throw "missing" }
        $dir = [IO.Path]::GetDirectoryName($target)
        if ([string]::IsNullOrEmpty($dir)) { $dir = $null }
        [void][ShortDeckShell]::AllowSetForegroundWindow(-1)
        $code = [int64][ShortDeckShell]::ShellExecute([IntPtr]::Zero, "open", $target, $null, $dir, 1)
        if ($code -le 32) { throw "shell-$code" }
        Send-Reply $id @{}
      }
      default { throw "unknown-op" }
    }
  } catch {
    $failId = 0
    try { $failId = [int]$msg.id } catch { $failId = 0 }
    Send-Reply $failId @{ ok = $false; error = [string]$_.Exception.Message }
  }
}
