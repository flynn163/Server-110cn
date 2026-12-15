[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ClientDirectory,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/ClientAssets')
)
$ErrorActionPreference='Stop'
$clientRoot=[IO.Path]::GetFullPath($ClientDirectory)
$outputRoot=[IO.Path]::GetFullPath($OutputDirectory)
$mediaRoot=Join-Path $clientRoot 'TCLS/ui/movie/static/media'
$cssRoot=Join-Path $clientRoot 'TCLS/ui/movie/static/css'
$images=@(
    @{Name='winbg.png';Width=1200;Height=690},
    @{Name='gamerole.png';Width=480;Height=624},
    @{Name='aside-bg.png';Width=329;Height=608},
    @{Name='btn-lg.png';Width=222;Height=160},
    @{Name='btn-login.png';Width=476;Height=239}
)
Add-Type -AssemblyName System.Drawing
function Assert-ImageSize([string]$Path,[int]$Width,[int]$Height){
    $bitmap=[Drawing.Image]::FromFile($Path)
    try{
        if($bitmap.Width -ne $Width -or $bitmap.Height -ne $Height){
            throw ('Unexpected client UI image dimensions: '+$Path+'; expected '+$Width+'x'+$Height)
        }
    }finally{$bitmap.Dispose()}
}
foreach($image in $images){
    $source=Join-Path $mediaRoot $image.Name
    if(!(Test-Path -LiteralPath $source -PathType Leaf)){throw ('Missing client UI resource: '+$source)}
    Assert-ImageSize $source $image.Width $image.Height
}
$logoPattern='\.aside-logo:before\s*\{[^}]*?url\(data:image/png;base64,([A-Za-z0-9+/=]+)\)'
$controlsPattern='\.win-btn\s*\{[^}]*?url\(data:image/png;base64,([A-Za-z0-9+/=]+)\)'
$cssPath=$null
$logo=$null
$controls=$null
foreach($candidate in @(Get-ChildItem -LiteralPath $cssRoot -Filter 'main*.css' -File | Sort-Object @{Expression={$_.Name -ne 'main.chunk.css'}},Name)){
    $css=[IO.File]::ReadAllText($candidate.FullName)
    $logo=[regex]::Match($css,$logoPattern)
    $controls=[regex]::Match($css,$controlsPattern)
    if($logo.Success -and $controls.Success){$cssPath=$candidate.FullName;break}
}
if(!$cssPath){throw ('Missing native DNF logo/window-control CSS resources under '+$cssRoot)}
[IO.Directory]::CreateDirectory($outputRoot)|Out-Null
$manifest=@()
foreach($image in $images){
    $source=Join-Path $mediaRoot $image.Name
    $destination=Join-Path $outputRoot $image.Name
    Copy-Item -LiteralPath $source -Destination $destination -Force
    $manifest+= [ordered]@{file=$image.Name;source=('TCLS/ui/movie/static/media/'+$image.Name);sha256=(Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash}
}
foreach($embedded in @(
    @{Name='dnf-logo.png';Match=$logo;Selector='.aside-logo:before';Width=149;Height=103},
    @{Name='window-controls.png';Match=$controls;Selector='.win-btn';Width=87;Height=116}
)){
    $destination=Join-Path $outputRoot $embedded.Name
    [IO.File]::WriteAllBytes($destination,[Convert]::FromBase64String($embedded.Match.Groups[1].Value))
    Assert-ImageSize $destination $embedded.Width $embedded.Height
    $relativeCss=$cssPath.Substring($clientRoot.Length+1).Replace('\','/')
    $manifest+= [ordered]@{file=$embedded.Name;source=($relativeCss+' '+$embedded.Selector);sha256=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash}
}
[IO.File]::WriteAllText((Join-Path $outputRoot 'source-manifest.json'),([ordered]@{schema=1;files=$manifest}|ConvertTo-Json -Depth 4),[Text.UTF8Encoding]::new($false))
Write-Output ('Prepared native client UI assets: '+$outputRoot)
