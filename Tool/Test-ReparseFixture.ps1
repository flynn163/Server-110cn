# Only used in owned Windows test sandboxes. On a restricted account the
# junction tests the same leaf reparse guard, not file symlink traversal.
function New-DiagnosticFixtureLink([string]$Path,[string]$Target,[string]$Sandbox) {
    $prefix=[IO.Path]::GetFullPath($Sandbox).TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
    foreach($item in @($Path,$Target)){
        if(![IO.Path]::GetFullPath($item).StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Test link outside its sandbox.'}
    }
    try{
        New-Item -ItemType SymbolicLink -Path $Path -Target $Target -ErrorAction Stop | Out-Null
    }catch{
        $cause=$_.Exception.GetBaseException()
        if($cause -isnot [ComponentModel.Win32Exception] -or $cause.NativeErrorCode -ne 1314){throw}
        $folder=$Target
        if(![IO.Directory]::Exists($folder)){
            $folder=Join-Path $Sandbox ('junction-'+[Guid]::NewGuid().ToString('N'))
            [IO.Directory]::CreateDirectory($folder)|Out-Null
        }
        New-Item -ItemType Junction -Path $Path -Target $folder -ErrorAction Stop | Out-Null
        Write-Host ('NTFS junction fixture (no symlink privilege): '+[IO.Path]::GetFileName($Path))
    }
    if(!([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint)){throw 'Expected a reparse point.'}
}

function Remove-DiagnosticFixtureLink([string]$Path) {
    if(![IO.Directory]::Exists($Path) -and ![IO.File]::Exists($Path)){return}
    $attributes=[IO.File]::GetAttributes($Path)
    if(!($attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Refusing to remove a non-link.'}
    if($attributes -band [IO.FileAttributes]::Directory){[IO.Directory]::Delete($Path)}
    else{[IO.File]::Delete($Path)}
}
