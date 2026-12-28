param([string]$OutputPath = (Join-Path $PSScriptRoot '..\NebulaMeter.exe'))
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try{
$fx="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs=@('System.Web.Extensions','System.Security','System.Xaml','WindowsBase','PresentationCore','PresentationFramework') | ForEach-Object { if(Test-Path "$fx\WPF\$_.dll"){"/r:$fx\WPF\$_.dll"}else{"/r:$fx\$_.dll"} }
function Build([string[]]$opts){ & "$fx\csc.exe" /nologo /utf8output /optimize+ /langversion:5 @refs @opts Meter.cs State.cs Nebula.cs App.cs CodexLink.cs; if($LASTEXITCODE){throw 'Compile error'} }
$out=Join-Path ([IO.Path]::GetTempPath()) ('meter-tests-'+[guid]::NewGuid().ToString()+'.exe')
try{Build @("/out:$out",'/main:Tests','Tests.cs'); & $out; if($LASTEXITCODE){throw 'Test failed'}}finally{if(Test-Path $out){Remove-Item -LiteralPath $out}}
Build @('/target:winexe',"/out:$OutputPath",'/win32manifest:app.manifest')


} finally { Pop-Location }
