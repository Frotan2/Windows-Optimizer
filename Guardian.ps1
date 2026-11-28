# Windows PowerShell 5.1; no administrator required.
param([ValidateSet('GUI','Audit','Maintenance')][string]$Mode='GUI')
$ErrorActionPreference='Stop'
$script:GuardianSource=$PSCommandPath
$HomeDir=Join-Path $env:LOCALAPPDATA 'SystemGuardian'
New-Item -ItemType Directory -Path $HomeDir -Force | Out-Null
$Log=Join-Path $HomeDir 'history.jsonl'
function Record($kind,$data) { try { @{time=(Get-Date).ToString('o');kind=$kind;data=$data} | ConvertTo-Json -Depth 5 -Compress | Add-Content -LiteralPath $Log -Encoding UTF8 } catch { Write-Warning $_ } }
function Audit {
 $os=Get-CimInstance Win32_OperatingSystem; $cpu=Get-CimInstance Win32_Processor; $disk=Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3'
 $startup=@(Get-CimInstance Win32_StartupCommand | Select-Object Name,Location,User)
 $apps=@(foreach($p in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*','HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*')) { Get-ItemProperty $p -ErrorAction SilentlyContinue | Where-Object DisplayName | Select-Object DisplayName,DisplayVersion,Publisher })
 $defender=try { Get-MpComputerStatus -ErrorAction Stop | Select-Object AntivirusEnabled,RealTimeProtectionEnabled,AntivirusSignatureLastUpdated } catch { 'Unavailable' }
 $report=[ordered]@{Time=(Get-Date).ToString('o');Windows=$os.Caption;Build=$os.BuildNumber;CPU=@($cpu | Select-Object Name,LoadPercentage);RAMUsedPercent=[math]::Round(100*(1-$os.FreePhysicalMemory/$os.TotalVisibleMemorySize),1);Disks=@($disk | Select-Object DeviceID,@{n='FreeGB';e={[math]::Round($_.FreeSpace/1GB,1)}},@{n='SizeGB';e={[math]::Round($_.Size/1GB,1)}});Processes=@(Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 12 ProcessName,Id,@{n='RAM_MB';e={[math]::Round($_.WorkingSet64/1MB)}});Startup=$startup;InstalledApps=@($apps | Sort-Object DisplayName -Unique);RunningServices=@(Get-Service | Where-Object Status -eq Running | Select-Object Name,DisplayName);Defender=$defender}
 $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $HomeDir 'latest-audit.json') -Encoding UTF8
 Record 'audit' @{ram=$report.RAMUsedPercent;startup=$startup.Count}; return $report
}
function TempFiles {
 $root=Join-Path $env:LOCALAPPDATA 'Temp'; if(!(Test-Path -LiteralPath $root -PathType Container)){return}
 $r=Get-Item -LiteralPath $root -Force; if($r.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Temp root is a reparse point.'}
 $cut=(Get-Date).AddDays(-14)
 Get-ChildItem -LiteralPath $root -File -Force -ErrorAction SilentlyContinue | Where-Object { !($_.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::System -bor [IO.FileAttributes]::ReadOnly)) -and $_.LastWriteTime -lt $cut -and $_.Extension -in '.tmp','.temp' }
}
function Clean($files) {
 $n=0;$bytes=0;$skipped=0
 foreach($f in $files){try{ $fresh=Get-Item -LiteralPath $f.FullName -Force; if($fresh.PSIsContainer -or ($fresh.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::System -bor [IO.FileAttributes]::ReadOnly)) -or $fresh.LastWriteTime -ge (Get-Date).AddDays(-14) -or $fresh.Extension -notin '.tmp','.temp'){ $skipped++;continue }; $size=$fresh.Length; Remove-Item -LiteralPath $fresh.FullName -ErrorAction Stop; $n++;$bytes+=$size }catch{$skipped++}}
 $result=@{deleted=$n;bytes=$bytes;skipped=$skipped};Record 'cleanup' $result;return $result
}
if($Mode -ne 'GUI'){try{Audit | Out-Null; if($Mode -eq 'Maintenance'){Record 'maintenance' @{action='audit only; no automatic deletion'}};exit 0}catch{Record 'error' $_.Exception.Message;exit 1}}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$form=New-Object Windows.Forms.Form; $form.Text='System Guardian | Safe Windows Maintenance';$form.Size=New-Object Drawing.Size(940,680);$form.StartPosition='CenterScreen';$form.MinimumSize=$form.Size
$bar=New-Object Windows.Forms.FlowLayoutPanel;$bar.Dock='Top';$bar.Height=90;$bar.Padding=New-Object Windows.Forms.Padding(8);$form.Controls.Add($bar)
$out=New-Object Windows.Forms.TextBox;$out.Multiline=$true;$out.ReadOnly=$true;$out.ScrollBars='Both';$out.WordWrap=$false;$out.Dock='Fill';$out.Font=New-Object Drawing.Font('Consolas',10);$form.Controls.Add($out);$out.BringToFront()
function Button($label,$action){$b=New-Object Windows.Forms.Button;$b.Text=$label;$b.AutoSize=$true;$b.Height=32;$b.Add_Click({try{& $action}catch{$out.Text='Error: '+$_.Exception.Message}}.GetNewClosure());$bar.Controls.Add($b)}
Button 'Scan system' { $out.Text='Scanning...';$form.Refresh();$a=Audit;$out.Text=($a | ConvertTo-Json -Depth 6) }
Button 'Preview / clean temp' { $f=@(TempFiles);$total=($f | Measure-Object Length -Sum).Sum;$out.Text="Eligible files: $($f.Count) | MB: $([math]::Round($total/1MB,2))"+[Environment]::NewLine+($f.FullName -join [Environment]::NewLine);if($f.Count -gt 0 -and [Windows.Forms.MessageBox]::Show("Permanently delete $($f.Count) old temporary files? This cannot be undone.",'Confirm cleanup','YesNo','Warning') -eq 'Yes'){ $out.AppendText([Environment]::NewLine+((Clean $f)|ConvertTo-Json)) } }
Button 'Startup settings' { Start-Process 'ms-settings:startupapps' }
Button 'Installed apps' { Start-Process 'ms-settings:appsfeatures' }
Button 'Storage settings' { Start-Process 'ms-settings:storagesense' }
Button 'Power settings' { Start-Process 'ms-settings:powersleep' }
Button 'Weekly audit ON' { $dest=Join-Path $HomeDir 'Guardian.ps1';if($script:GuardianSource -ne $dest){Copy-Item -LiteralPath $script:GuardianSource -Destination $dest -Force};$exe=Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe';$act=New-ScheduledTaskAction -Execute $exe -Argument ('-NoProfile -NonInteractive -WindowStyle Hidden -File "'+$dest+'" -Mode Maintenance');$trigger=New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At 10am;$user=[Security.Principal.WindowsIdentity]::GetCurrent().Name;$principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited;$settings=New-ScheduledTaskSettingsSet -StartWhenAvailable;Register-ScheduledTask -TaskName 'SystemGuardian-WeeklyAudit' -Action $act -Trigger $trigger -Principal $principal -Settings $settings -Force | Out-Null;$out.Text='Weekly audit enabled (Sunday 10 AM, while signed in). No automatic deletion.' }
Button 'Weekly audit OFF' { Unregister-ScheduledTask -TaskName 'SystemGuardian-WeeklyAudit' -Confirm:$false -ErrorAction SilentlyContinue;$out.Text='Weekly audit disabled.' }
Button 'Reports folder' { Start-Process explorer.exe $HomeDir }
$out.Text=@('System Guardian v0.1','Start with Scan system. All reports stay local.','No services, security settings, or applications are changed automatically.','Weekly mode is audit-only. Temporary file cleanup requires confirmation.') -join [Environment]::NewLine
[void]$form.ShowDialog()
