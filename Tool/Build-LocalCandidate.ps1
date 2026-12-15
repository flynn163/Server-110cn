[CmdletBinding()]
param(
    [string]$Root = '',
    [switch]$DigestOnly,
    [ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedSourceDigest
)

# Dot-source this file to reuse Get-LocalSourceDigest without starting a build.
function ConvertTo-LocalCandidateArgument([string]$Value) {
    $builder = New-Object Text.StringBuilder
    [void]$builder.Append('"')
    $slashes = 0
    foreach ($character in $Value.ToCharArray()) {
        if ($character -eq [char]92) { $slashes++; continue }
        if ($character -eq [char]34) {
            [void]$builder.Append(('\' * (2 * $slashes + 1)))
            [void]$builder.Append('"')
        } else {
            [void]$builder.Append(('\' * $slashes))
            [void]$builder.Append($character)
        }
        $slashes = 0
    }
    [void]$builder.Append(('\' * (2 * $slashes)))
    [void]$builder.Append('"')
    return $builder.ToString()
}

function Invoke-LocalCandidateNative([string]$File, [string[]]$Arguments, [string]$WorkingDirectory) {
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = $File
    $info.Arguments = (($Arguments | ForEach-Object { ConvertTo-LocalCandidateArgument $_ }) -join ' ')
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = New-Object Text.UTF8Encoding($false)
    $info.StandardErrorEncoding = New-Object Text.UTF8Encoding($false)
    $process = [Diagnostics.Process]::Start($info)
    try {
        # Read both pipes concurrently, including Git's UTF-8, NUL-delimited paths.
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        return [pscustomobject]@{
            ExitCode = $process.ExitCode
            Stdout = $stdout.GetAwaiter().GetResult()
            Stderr = $stderr.GetAwaiter().GetResult()
        }
    } finally { $process.Dispose() }
}

function Invoke-LocalCandidateGit([string]$Repository, [string[]]$Arguments) {
    $git = (Get-Command git -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $result = Invoke-LocalCandidateNative $git (@('-C', $Repository, '-c', 'core.quotepath=false') + $Arguments) $Repository
    if ($result.ExitCode -ne 0) {
        throw ('Git failed (exit=' + $result.ExitCode + '): ' + $result.Stderr.Trim())
    }
    return $result.Stdout
}

function Initialize-LocalCandidateFileReader {
    if ('Serve100.Tools.LocalCandidateFileReader' -as [type]) { return }
    Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Security.Cryptography;

namespace Serve100.Tools
{
    public static class LocalCandidateFileReader
    {
        private static readonly char[] Separators = { '\\', '/' };

        public sealed class Record
        {
            public string Path { get; internal set; }
            public bool Exists { get; internal set; }
            public string SHA256 { get; internal set; }
        }

        private static string NormalizeBoundary(string boundary)
        {
            return Path.GetFullPath(boundary).TrimEnd(Separators);
        }

        public static void AssertNoReparse(string boundary, string path)
        {
            CheckAttributes(NormalizeBoundary(boundary), Path.GetFullPath(path));
        }

        private static FileAttributes? CheckAttributes(string boundary, string path)
        {
            string prefix = boundary + Path.DirectorySeparatorChar;
            if (!path.TrimEnd(Separators).Equals(boundary, StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Path is outside its permitted directory: " + path);

            // Check the current ancestors for every file, including after a build.
            FileAttributes? attributes = ReadAttributes(boundary);
            string current = boundary;
            if (path.Length > prefix.Length)
            {
                foreach (string part in path.Substring(prefix.Length).Split(Separators, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = Path.Combine(current, part);
                    attributes = ReadAttributes(current);
                }
            }
            return attributes;
        }

        private static FileAttributes? ReadAttributes(string path)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Reparse points are not supported in the build/deployment path: " + path);
            return attributes;
        }

        public static string GetChildPath(string boundary, string relative)
        {
            string root = NormalizeBoundary(boundary);
            string path = ResolveChildPath(root, relative);
            CheckAttributes(root, path);
            return path;
        }

        private static string ResolveChildPath(string boundary, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                throw new IOException("Expected a relative source path: " + relative);
            foreach (string part in relative.Split(Separators))
                if (part == ".." || part == "." || part.Length == 0)
                    throw new IOException("Invalid relative source path: " + relative);

            string path = Path.GetFullPath(Path.Combine(boundary, relative));
            if (!path.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Source path escaped its permitted directory: " + relative);
            return path;
        }

        public static Record[] ReadSourceFiles(string boundary, string[] paths, SHA256 algorithm)
        {
            string root = NormalizeBoundary(boundary);
            var records = new Record[paths.Length];
            for (int i = 0; i < paths.Length; i++)
            {
                string relative = paths[i];
                string path = ResolveChildPath(root, relative);
                FileAttributes? attributes = CheckAttributes(root, path);
                if (attributes.HasValue && (attributes.Value & FileAttributes.Directory) != 0)
                    throw new IOException("Git submodules/directories are not supported as source files: " + relative);
                string hash = "<DELETED>";
                if (attributes.HasValue)
                {
                    using (var stream = File.OpenRead(path))
                        hash = BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "");
                }
                records[i] = new Record { Path = relative, Exists = attributes.HasValue, SHA256 = hash };
            }
            return records;
        }
    }
}
'@
}

function Assert-LocalCandidateNoReparse([string]$Boundary, [string]$Path) {
    Initialize-LocalCandidateFileReader
    [Serve100.Tools.LocalCandidateFileReader]::AssertNoReparse($Boundary, $Path)
}

function Get-LocalCandidateChildPath([string]$Boundary, [string]$Relative) {
    Initialize-LocalCandidateFileReader
    return [Serve100.Tools.LocalCandidateFileReader]::GetChildPath($Boundary, $Relative)
}

function Test-LocalCandidateSourcePath([string]$Relative) {
    $parts = $Relative.Replace('\', '/').Split('/')
    foreach ($part in $parts) {
        if ($part -in @('.git', 'Work', 'runtime', 'artifacts', 'bin', 'obj', 'dist', '.vs', '__pycache__',
                'private-inputs', 'private-client', 'private-launcher', 'private-evidence', 'Handoff', 'client-start', 'LocalTools')) {
            return $false
        }
    }
    $name = $parts[$parts.Length - 1]
    if ($name -eq 'local.json' -or $name -like '*.local.json' -or
        $name -match '\.(db|db3|sqlite|sqlite3)(-.*)?$') { return $false }
    return $true
}

function Get-LocalCandidateFileHash([string]$Path) {
    $algorithm = New-LocalCandidateSha256
    try {
        $stream = [IO.File]::OpenRead($Path)
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-', '') }
        finally { $stream.Dispose() }
    } finally { $algorithm.Dispose() }
}

function New-LocalCandidateSha256 {
    if ($PSVersionTable.PSEdition -eq 'Desktop') { return [Security.Cryptography.SHA256CryptoServiceProvider]::new() }
    return [Security.Cryptography.SHA256]::Create()
}

function Get-LocalCandidateManifestDigest($Records) {
    $manifest = New-Object Text.StringBuilder
    foreach ($record in $Records) {
        [void]$manifest.Append($record.Path).Append([char]0).Append($record.SHA256).Append([char]0)
    }
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($manifest.ToString()))).Replace('-', '') }
    finally { $algorithm.Dispose() }
}

function Test-LocalCandidateGitRepo([string]$Repository) {
    $gitCmd = Get-Command git -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $gitCmd) { return $null }
    if (!(Test-Path -LiteralPath (Join-Path $Repository '.git'))) { return $null }
    $result = Invoke-LocalCandidateNative $gitCmd.Source @('-C', $Repository, '-c', 'core.quotepath=false', 'rev-parse', '--show-toplevel', '--verify', 'HEAD') $Repository
    if ($result.ExitCode -ne 0) { return $null }
    $identity = $result.Stdout.TrimEnd("`r", "`n") -split '\r?\n'
    if ($identity.Count -lt 2) { return $null }
    $gitRoot = [IO.Path]::GetFullPath($identity[0]).TrimEnd('\', '/')
    if (![string]::Equals($gitRoot, $Repository, [StringComparison]::OrdinalIgnoreCase)) { return $null }
    $commit = $identity[1]
    if ($commit -notmatch '^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$') { return $null }
    return [pscustomobject]@{ GitRoot = $gitRoot; SourceCommit = $commit }
}

function Test-LocalCandidateNonGitExcludedFile([string]$Relative) {
    $name = [IO.Path]::GetFileName($Relative)
    if ($name -match '(?i)\.(pvf|npk|pcap|pcapng|dmp|dump)$') { return $true }
    return $false
}

function Add-LocalCandidateNonGitDirectory([string]$Repository, [string]$Directory, $Names) {
    if (![IO.Directory]::Exists($Directory)) { return }
    $stack = New-Object 'Collections.Generic.Stack[string]'
    $stack.Push($Directory)
    $excludedDirs = @('.git', 'Work', 'runtime', 'artifacts', 'bin', 'obj', 'dist', '.vs', '__pycache__',
        'private-inputs', 'private-client', 'private-launcher', 'private-evidence', 'Handoff', 'client-start', 'LocalTools', 'logs')
    while ($stack.Count -gt 0) {
        $current = $stack.Pop()
        foreach ($sub in [IO.Directory]::EnumerateDirectories($current)) {
            $leaf = [IO.Path]::GetFileName($sub)
            if ($leaf -in $excludedDirs) { continue }
            $stack.Push($sub)
        }
        foreach ($file in [IO.Directory]::EnumerateFiles($current)) {
            $relative = $file.Substring($Repository.Length + 1).Replace('\', '/')
            if ((Test-LocalCandidateSourcePath $relative) -and !(Test-LocalCandidateNonGitExcludedFile $relative)) {
                [void]$Names.Add($relative)
            }
        }
    }
}

function Get-LocalCandidateNonGitPaths([string]$Repository, [string[]]$Scope) {
    $names = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    if (!$Scope -or $Scope.Count -eq 0 -or ($Scope -contains '.')) {
        Add-LocalCandidateNonGitDirectory $Repository $Repository $names
    } else {
        foreach ($entry in $Scope) {
            if ([string]::IsNullOrWhiteSpace($entry)) { continue }
            if ($entry.StartsWith(':(top,glob)', [StringComparison]::Ordinal)) {
                $pattern = $entry.Substring(':(top,glob)'.Length)
                foreach ($file in [IO.Directory]::EnumerateFiles($Repository, $pattern, [IO.SearchOption]::TopDirectoryOnly)) {
                    $relative = $file.Substring($Repository.Length + 1).Replace('\', '/')
                    if ((Test-LocalCandidateSourcePath $relative) -and !(Test-LocalCandidateNonGitExcludedFile $relative)) {
                        [void]$names.Add($relative)
                    }
                }
                continue
            }
            $normalized = $entry.Replace('\', '/').Trim('/')
            $target = Join-Path $Repository $normalized
            if ([IO.Directory]::Exists($target)) {
                Add-LocalCandidateNonGitDirectory $Repository $target $names
            } elseif ([IO.File]::Exists($target)) {
                if ((Test-LocalCandidateSourcePath $normalized) -and !(Test-LocalCandidateNonGitExcludedFile $normalized)) {
                    [void]$names.Add($normalized)
                }
            }
        }
    }
    [string[]]$paths = @($names)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    return $paths
}

function Get-LocalCandidateSourceState([string]$Repository, [string[]]$Scope = @('.')) {
    $repositoryPath = [IO.Path]::GetFullPath($Repository).TrimEnd('\', '/')
    if (![IO.Directory]::Exists($repositoryPath)) { throw ('Repository does not exist: ' + $repositoryPath) }
    Assert-LocalCandidateNoReparse $repositoryPath $repositoryPath
    $gitInfo = Test-LocalCandidateGitRepo $repositoryPath
    if ($null -ne $gitInfo) {
        $commit = $gitInfo.SourceCommit
        $text = Invoke-LocalCandidateGit $repositoryPath (@('ls-files', '--cached', '--others', '--exclude-standard', '-z', '--') + $Scope)
        $names = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
        foreach ($name in $text.Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries)) {
            $relative = $name.Replace('\', '/')
            if (Test-LocalCandidateSourcePath $relative) { [void]$names.Add($relative) }
        }
        [string[]]$paths = @($names)
        [Array]::Sort($paths, [StringComparer]::Ordinal)
        $hasGitRepo = $true
    } else {
        $commit = $null
        [string[]]$paths = @(Get-LocalCandidateNonGitPaths $repositoryPath $Scope)
        $hasGitRepo = $false
    }
    $algorithm = New-LocalCandidateSha256
    try { $records = [Serve100.Tools.LocalCandidateFileReader]::ReadSourceFiles($repositoryPath, $paths, $algorithm) }
    finally { $algorithm.Dispose() }
    $digest = Get-LocalCandidateManifestDigest $records
    return [pscustomobject]@{ Root = $repositoryPath; HasGitRepo = $hasGitRepo; SourceCommit = $commit; SourceDigest = $digest; Files = $records }
}

# The deployment snapshot remains repository-wide. Only the server build cache
# excludes unrelated launcher/docs changes; actual binaries are verified separately.
function Get-LocalServerBuildDigest([string]$Repository, $SourceState=$null) {
    if(!$SourceState){
        # Avoid hashing launcher binaries/assets and unrelated documentation on every start.
        $scope=@('Server','Tool/Build-Source.ps1',':(top,glob)*.props',':(top,glob)*.targets',':(top,glob)*.rsp',':(top,glob)*.json',':(top,glob)*.config','.editorconfig','.gitignore')
        $SourceState=Get-LocalCandidateSourceState $Repository $scope
    }
    $records=@($SourceState.Files | Where-Object {
        $_.Path.StartsWith('Server/',[StringComparison]::Ordinal) -or
        $_.Path -eq 'Tool/Build-Source.ps1' -or
        ($_.Path -notmatch '/' -and $_.Path -match '(?i)(\.(props|targets|rsp|json|config)$|^\.editorconfig$|^\.gitignore$)')
    })
    $sdk=Invoke-LocalCandidateNative 'dotnet' @('--version') $Repository
    if($sdk.ExitCode -ne 0){throw 'Cannot determine server build SDK.'}
    $records+=@([pscustomobject]@{Path='@sdk';SHA256=$sdk.Stdout.Trim()})
    # Include inherited build settings above the checkout, without machine paths.
    $ancestor=[IO.Directory]::GetParent($Repository);$depth=0
    while($ancestor){
        foreach($name in @('global.json','NuGet.Config','Directory.Build.props','Directory.Build.targets','Directory.Build.rsp','Directory.Packages.props','Directory.Packages.targets','.editorconfig')){
            $file=Join-Path $ancestor.FullName $name
            $records+=@([pscustomobject]@{Path=('@ancestor/'+$depth+'/'+$name);SHA256=$(if([IO.File]::Exists($file)){Get-LocalCandidateFileHash $file}else{'<MISSING>'})})
        }
        $ancestor=$ancestor.Parent;$depth++
    }
    return Get-LocalCandidateManifestDigest $records
}
function Get-LocalServerArtifacts([string]$Repository) {
    $directory=Get-LocalCandidateChildPath $Repository 'Server/artifacts/bin/Serve100.Host/release'
    if(![IO.File]::Exists((Join-Path $directory 'Serve100.Host.dll'))){return @()}
    return @(Get-ChildItem -LiteralPath $directory -File -Recurse | Sort-Object FullName | ForEach-Object {
        Assert-LocalCandidateNoReparse $directory $_.FullName
        [pscustomobject]@{Path=$_.FullName.Substring($directory.Length+1).Replace('\','/');SHA256=(Get-LocalCandidateFileHash $_.FullName)}
    })
}
function Test-LocalServerBuildReusable([string]$Repository, $Receipt) {
    if(!$Receipt -or !$Receipt.ServerBuildDigest -or !$Receipt.ServerArtifacts){return $false}
    if($Receipt.ServerBuildDigest -ne (Get-LocalServerBuildDigest $Repository)){return $false}
    $files=@(Get-LocalServerArtifacts $Repository)
    return $files.Count -gt 0 -and (Get-LocalCandidateManifestDigest $files) -eq (Get-LocalCandidateManifestDigest $Receipt.ServerArtifacts)
}

function Get-LocalCandidateDeploymentState([string]$Repository) {
    # These files remain in the main checkout when only artifacts are installed.
    # Include the ignored local configuration and PVF without copying either.
    $state = Get-LocalCandidateSourceState $Repository @('Server/config', 'Server/Data')
    $records = @{}
    foreach ($record in $state.Files) { $records[$record.Path] = $record }
    foreach ($relative in @('Server/config/local.json', 'Server/Data/Pvf/Script.pvf')) {
        $path = Get-LocalCandidateChildPath $state.Root $relative
        $exists = [IO.File]::Exists($path)
        $records[$relative] = [pscustomobject]@{ Path = $relative; Exists = $exists; SHA256 = $(if ($exists) { Get-LocalCandidateFileHash $path } else { '<DELETED>' }) }
    }
    [string[]]$paths = @($records.Keys)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $files = @($paths | ForEach-Object { $records[$_] })
    return [pscustomobject]@{ Root = $state.Root; SourceDigest = (Get-LocalCandidateManifestDigest $files); Files = $files }
}

function Get-LocalSourceDigest {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Root)
    $ErrorActionPreference = 'Stop'
    return (Get-LocalCandidateSourceState $Root).SourceDigest
}

function Assert-LocalCandidateSourceFrozen($Initial) {
    $current = Get-LocalCandidateSourceState $Initial.Root
    if ($current.SourceDigest -ne $Initial.SourceDigest) {
        throw ('Source snapshot changed: ' + $Initial.Root + '. Preserve the candidate and rebuild from stable source.')
    }
}

function Assert-LocalCandidateBuildReady($Snapshot, $Deployment) {
    Assert-LocalCandidateSourceFrozen $Snapshot
    $current = Get-LocalCandidateDeploymentState $Deployment.Root
    if ($current.SourceDigest -ne $Deployment.SourceDigest) {
        throw 'The runtime configuration or resources changed during the candidate build. The candidate cannot be installed with different runtime inputs.'
    }
}

function Copy-LocalCandidateSource($Initial, [string]$Candidate) {
    # Reuse this private checkout across retries; never restart compilation for
    # a main-checkout edit after a complete snapshot has already been frozen.
    $known = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
    $candidatePath = [IO.Path]::GetFullPath($Candidate).TrimEnd('\', '/')
    if ($null -ne (Test-LocalCandidateGitRepo $candidatePath)) {
        $names = Invoke-LocalCandidateGit $candidatePath @('ls-files', '--cached', '-z', '--', '.')
        foreach ($name in $names.Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries)) { [void]$known.Add($name.Replace('\', '/')) }
    } elseif ([IO.Directory]::Exists($candidatePath)) {
        foreach ($existing in Get-LocalCandidateNonGitPaths $candidatePath @('.')) { [void]$known.Add($existing) }
    }
    $sourceRoot = $Initial.Root
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            if ($attempt -gt 1) { $Initial = Get-LocalCandidateSourceState $sourceRoot }
            $wanted = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::Ordinal)
            foreach ($record in $Initial.Files) { [void]$wanted.Add($record.Path) }
            # Include prior copied untracked files so a removed/renamed source
            # cannot survive in the candidate from an unsuccessful attempt.
            foreach ($relative in $known) {
                if (!$wanted.Contains($relative) -or !(Test-LocalCandidateSourcePath $relative)) {
                    $target = Get-LocalCandidateChildPath $Candidate $relative
                    if ([IO.Directory]::Exists($target)) { throw ('Refusing to remove a candidate source directory: ' + $relative) }
                    if ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
                }
            }
            foreach ($record in $Initial.Files) {
                [void]$known.Add($record.Path)
                $target = Get-LocalCandidateChildPath $Candidate $record.Path
                if (!$record.Exists) {
                    if ([IO.Directory]::Exists($target)) { throw ('Refusing to remove a candidate source directory: ' + $record.Path) }
                    if ([IO.File]::Exists($target)) { [IO.File]::Delete($target) }
                    continue
                }
                $source = Get-LocalCandidateChildPath $sourceRoot $record.Path
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                Assert-LocalCandidateNoReparse $Candidate $target
                [IO.File]::Copy($source, $target, $true)
                if ((Get-LocalCandidateFileHash $target) -ne $record.SHA256) { throw ('Source changed while copying the candidate: ' + $record.Path) }
            }
            Assert-LocalCandidateSourceFrozen $Initial
            return $Initial
        } catch {
            $failure = $_.Exception
            while ($failure.InnerException) { $failure = $failure.InnerException }
            $code = $failure.HResult -band 0xffff
            $race = $failure.Message.StartsWith('Source changed while copying the candidate: ') -or
                $failure.Message.StartsWith('Source snapshot changed: ') -or
                ($failure -is [IO.IOException] -and $code -in @(2,3,32,33))
            if (!$race) { throw }
            if ($attempt -eq 5) { throw ('Source kept changing during 5 snapshot attempts; no compilation or installation was performed. Retry after current edits finish. Last conflict: ' + $failure.Message) }
            Write-Host ('源码在复制期间发生变化，正在重新冻结候选（'+($attempt+1)+'/5）；尚未开始编译。')
            Start-Sleep -Milliseconds 250
        }
    }
}

function Add-LocalCandidateConfigValues($Node, [string]$Prefix, $Values) {
    foreach ($property in $Node.PSObject.Properties) {
        $key = $Prefix + $property.Name
        if ($property.Value -is [pscustomobject]) {
            Add-LocalCandidateConfigValues $property.Value ($key + ':') $Values
        } elseif ($property.Value -isnot [array]) {
            if ($Values.ContainsKey($key)) { throw 'The effective MySQL configuration has a duplicated JSON key.' }
            $Values.Add($key, $property.Value)
        }
    }
}

function Get-LocalStorageSettings([string]$ServerRoot) {
    $settings = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($relative in @('config/server.json', 'config/local.json')) {
        $path = Get-LocalCandidateChildPath $ServerRoot $relative
        if (![IO.File]::Exists($path)) {
            if ($relative.EndsWith('/server.json')) { throw 'The required server configuration is absent.' }
            continue
        }
        try { $node = [IO.File]::ReadAllText($path) | ConvertFrom-Json }
        catch { throw 'The effective MySQL configuration cannot be parsed.' }
        if ($node -isnot [pscustomobject]) { throw 'The effective MySQL configuration cannot be parsed.' }
        $layer = New-Object 'Collections.Generic.Dictionary[string,object]' ([StringComparer]::OrdinalIgnoreCase)
        Add-LocalCandidateConfigValues $node '' $layer
        foreach ($key in $layer.Keys) { $settings[$key] = $layer[$key] }
    }
    $environment = [Environment]::GetEnvironmentVariables()
    $prefix = 'SERVE100_NEXT_'
    $seen = New-Object 'Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($name in $environment.Keys) {
        if (!$name.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        $key = $name.Substring($prefix.Length).Replace('__', ':')
        if ($key -inotmatch '^(Storage:(Provider|Database|TestDatabase|MySql:.*)|Gameplay:LocalAccountEnabled)$') { continue }
        if (!$seen.Add($key)) { throw 'The effective MySQL configuration has a duplicated environment override.' }
        $settings[$key] = $environment[$name]
    }
    return ,$settings
}

function Get-LocalCandidateMySqlTarget([string]$Repository) {
    $serverDirectory = Get-LocalCandidateChildPath $Repository 'Server'
    $settings = Get-LocalStorageSettings $serverDirectory
    $database = $settings['Storage:MySql:Database']
    $variable = $settings['Storage:MySql:ConnectionStringEnvironmentVariable']
    $databaseId = [Guid]::Empty
    $serverUuid = [Guid]::Empty
    if ($settings['Storage:Provider'] -ine 'MySql' -or $null -ne $settings['Storage:Database'] -or
        $null -ne $settings['Storage:TestDatabase'] -or $null -ne $settings['Storage:MySql:ConnectionString'] -or
        $database -cnotmatch '\A[A-Za-z0-9_]{1,64}\z' -or $variable -cnotmatch '\A[A-Za-z0-9_]+\z' -or
        ![Guid]::TryParseExact($settings['Storage:MySql:DatabaseId'], 'D', [ref]$databaseId) -or $databaseId -eq [Guid]::Empty -or
        ![Guid]::TryParseExact($settings['Storage:MySql:ServerUuid'], 'D', [ref]$serverUuid) -or $serverUuid -eq [Guid]::Empty) {
        throw 'The effective MySQL configuration must name a schema, two database identities and a runtime credential reference.'
    }
    $port = 0
    try {
        $options = New-Object Data.Common.DbConnectionStringBuilder
        $options.set_ConnectionString([Environment]::GetEnvironmentVariable($variable))
        if (!$options.ContainsKey('Port') -or ![int]::TryParse($options['Port'], [ref]$port) -or $port -lt 1 -or $port -gt 65535) {
            throw 'Invalid MySQL port.'
        }
    } catch { throw 'The effective MySQL configuration requires a runtime connection with an explicit port.' }
    $localEntry = $false
    $setting = $settings['Gameplay:LocalAccountEnabled']
    if ($null -ne $setting -and ![bool]::TryParse($setting, [ref]$localEntry)) {
        throw 'The effective MySQL configuration contains an invalid LocalAccountEnabled value.'
    }
    return [pscustomobject]@{ Database = $database; DatabaseId = $databaseId; ServerUuid = $serverUuid; Port = $port
        Modules = $(if ($localEntry) { 'foundation,local-entry' } else { 'foundation' }) }
}

function Assert-LocalCandidateBackupTarget($Manifest, [string]$Repository) {
    $target = Get-LocalCandidateMySqlTarget $Repository
    if ($Manifest.Database -cne $target.Database -or [Guid]$Manifest.DatabaseId -ne $target.DatabaseId -or
        [Guid]$Manifest.ServerUuid -ne $target.ServerUuid -or $Manifest.Port -ne $target.Port -or $Manifest.Modules -cne $target.Modules) {
        throw 'The backup differs from the effective MySQL target.'
    }
}

function Assert-LocalCandidateStoppedDataBackup([string]$Root, [string]$Backup, $Expected = $null) {
    # Local-Run holds the lifecycle lock. This is offline candidate evidence.
    # The database activation and writer-generation handoff have their own gate.
    $repository = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $work = Get-LocalCandidateChildPath $repository 'Work'
    if ([string]::IsNullOrWhiteSpace($Backup)) { throw 'A stopped MySQL backup directory is required.' }
    $backupPath = [IO.Path]::GetFullPath($(if ([IO.Path]::IsPathRooted($Backup)) { $Backup } else { Join-Path $repository $Backup })).TrimEnd('\', '/')
    if (!$backupPath.StartsWith($work + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The stopped MySQL backup must be a directory under this repository Work.'
    }
    Assert-LocalCandidateNoReparse $repository $backupPath
    if (![IO.Directory]::Exists($backupPath)) { throw 'The stopped MySQL backup directory is absent.' }
    $manifestPath = Get-LocalCandidateChildPath $backupPath 'manifest.json'
    $payloadPath = Get-LocalCandidateChildPath $backupPath 'backup.sql'
    if (![IO.File]::Exists($manifestPath) -or ![IO.File]::Exists($payloadPath) -or
        [IO.Directory]::GetFileSystemEntries($backupPath).Length -ne 2) {
        throw 'The MySQL backup directory must contain exactly the expected backup files.'
    }
    Assert-LocalCandidateServerStopped $repository
    $manifestStream = [IO.File]::OpenRead($manifestPath)
    try {
        if ($manifestStream.Length -gt 65536) { throw 'The MySQL backup manifest is too large.' }
        $algorithm = New-LocalCandidateSha256
        try { $manifestHash = [BitConverter]::ToString($algorithm.ComputeHash($manifestStream)).Replace('-', '') }
        finally { $algorithm.Dispose() }
        if ($Expected -and (![string]::Equals($Expected.BackupPath, $backupPath, [StringComparison]::OrdinalIgnoreCase) -or $Expected.ManifestSHA256 -cne $manifestHash)) {
            throw 'The MySQL backup proof changed during candidate preparation.'
        }
        $manifestStream.Position = 0
        $reader = [IO.StreamReader]::new($manifestStream, [Text.UTF8Encoding]::new($false, $true), $false, 4096, $true)
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
        catch { throw 'The MySQL backup manifest cannot be parsed.' }
        finally { $reader.Dispose() }

        $backupId = [Guid]::Empty
        $backupUuid = [Guid]::Empty
        if ($manifest -isnot [pscustomobject]) { throw 'The stopped-data backup has an invalid MySQL backup manifest.' }
        foreach ($field in @('Format','RecoveryMode','DatabaseId','ServerUuid','ServerVersion','Database','Modules','Phase',
                'Payload','Sha256','CandidateRoot','CandidateSourceDigest')) {
            if ($manifest.$field -isnot [string]) { throw 'The stopped-data backup has an invalid MySQL backup manifest.' }
        }
        if ($manifest.Format -cne 'S9A1-MySqlBackup/v1' -or
            $manifest.RecoveryMode -cne 'FullSnapshot' -or $manifest.Payload -cne 'backup.sql' -or
            $manifest.Phase -cnotin @('Validated', 'Active') -or $manifest.ServerVersion -cnotmatch '\A8\.4\.\d+(?:-log)?\z' -or
            ($manifest.Port -isnot [int] -and $manifest.Port -isnot [long]) -or $manifest.Port -lt 1 -or $manifest.Port -gt 65535 -or
            ($manifest.WriterGeneration -isnot [int] -and $manifest.WriterGeneration -isnot [long]) -or $manifest.WriterGeneration -lt 0 -or
            ($manifest.Phase -ceq 'Validated' -and $manifest.WriterGeneration -ne 0) -or
            ($manifest.Bytes -isnot [int] -and $manifest.Bytes -isnot [long]) -or $manifest.Bytes -le 0 -or
            $manifest.Sha256 -cnotmatch '\A[0-9a-fA-F]{64}\z' -or $manifest.CandidateSourceDigest -cnotmatch '\A[0-9a-fA-F]{64}\z' -or
            ![Guid]::TryParseExact($manifest.DatabaseId, 'D', [ref]$backupId) -or $backupId -eq [Guid]::Empty -or
            ![Guid]::TryParseExact($manifest.ServerUuid, 'D', [ref]$backupUuid) -or $backupUuid -eq [Guid]::Empty) {
            throw 'The stopped-data backup has an invalid MySQL backup manifest.'
        }
        if (![IO.Path]::IsPathRooted([string]$manifest.CandidateRoot) -or
            ![string]::Equals([IO.Path]::GetFullPath($manifest.CandidateRoot).TrimEnd('\', '/'), $repository, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'The MySQL backup identifies a different candidate repository.'
        }
        $source = Get-LocalCandidateSourceState $repository
        if ($manifest.CandidateSourceDigest -ine $source.SourceDigest) {
            throw 'The MySQL backup source differs from the current source.'
        }
        Assert-LocalCandidateBackupTarget $manifest $repository

        $payload = [IO.File]::OpenRead($payloadPath)
        try {
            if ($payload.Length -ne $manifest.Bytes) { throw 'The MySQL backup payload size differs from its manifest.' }
            $algorithm = New-LocalCandidateSha256
            try { $payloadHash = [BitConverter]::ToString($algorithm.ComputeHash($payload)).Replace('-', '') }
            finally { $algorithm.Dispose() }
            if ($payloadHash -ine $manifest.Sha256) { throw 'The MySQL backup payload hash differs from its manifest.' }
            Assert-LocalCandidateSourceFrozen $source
            Assert-LocalCandidateBackupTarget $manifest $repository
            Assert-LocalCandidateServerStopped $repository
        } finally { $payload.Dispose() }
        return [pscustomobject]@{ BackupPath = $backupPath; ManifestSHA256 = $manifestHash; SourceDigest = $source.SourceDigest
            DatabaseId = $backupId; Phase = $manifest.Phase; WriterGeneration = [long]$manifest.WriterGeneration }
    } finally { $manifestStream.Dispose() }
}


function Assert-LocalCandidateServerStopped([string]$Repository) {
    $next = Get-LocalCandidateChildPath $Repository 'Server'
    $hostDll = Get-LocalCandidateChildPath $next 'artifacts/bin/Serve100.Host/release/Serve100.Host.dll'
    $hostExe = [IO.Path]::ChangeExtension($hostDll, '.exe')
    # Catch a live Host even when readiness is absent or stale. Match the complete
    # executable/DLL argument path, never a same-named server in another checkout.
    $hostArgument = '(?i)(?:^|[\s"])' + [Regex]::Escape($hostDll) + '(?=$|[\s"])'
    foreach ($row in @(Get-CimInstance Win32_Process -Filter "Name='dotnet.exe' OR Name='Serve100.Host.exe'" -ErrorAction Stop)) {
        $nativeMatch = $row.ExecutablePath -and [string]::Equals([IO.Path]::GetFullPath([string]$row.ExecutablePath), $hostExe, [StringComparison]::OrdinalIgnoreCase)
        if ($nativeMatch -or ($row.CommandLine -and [Regex]::IsMatch([string]$row.CommandLine, $hostArgument))) {
            throw ('Stop this repository server before building/deploying: PID=' + $row.ProcessId + '; executable=' + $row.ExecutablePath + '; started=' + $row.CreationDate)
        }
    }
    $ready = Get-LocalCandidateChildPath $next 'runtime/next-ready.json'
    if (![IO.File]::Exists($ready)) { return }
    try { $metadata = [IO.File]::ReadAllText($ready) | ConvertFrom-Json } catch { return }
    if (!$metadata.HostPath -or ![string]::Equals([IO.Path]::GetFullPath([string]$metadata.HostPath), $hostDll, [StringComparison]::OrdinalIgnoreCase)) { return }
    $process = $null
    try {
        $process = [Diagnostics.Process]::GetProcessById([int]$metadata.ProcessId)
        $readyMatches = !$process.HasExited -and $process.StartTime.ToUniversalTime().Ticks -eq [long]$metadata.StartedUtcTicks
    } catch { $readyMatches = $false } finally { if ($process) { $process.Dispose() } }
    if ($readyMatches) { throw ('The matching repository Host is still running: PID=' + $metadata.ProcessId) }
}

if (!$Root) { $Root = Split-Path -Parent $PSScriptRoot }
if ($MyInvocation.InvocationName -eq '.') { return }
$ErrorActionPreference = 'Stop'
$buildLock = $null
$run = $null
try {
    $initial = Get-LocalCandidateSourceState $Root
    if ($DigestOnly) { [Console]::Out.WriteLine($initial.SourceDigest); exit 0 }
    if ($ExpectedSourceDigest -and $initial.SourceDigest -ine $ExpectedSourceDigest) { throw 'The MySQL backup source differs from the current candidate source.' }
    if ($env:OS -ne 'Windows_NT') { throw 'Local candidate deployment requires Windows PowerShell and the Windows process boundary.' }
    $deployment = Get-LocalCandidateDeploymentState $initial.Root
    Assert-LocalCandidateServerStopped $initial.Root
    $builds = Get-LocalCandidateChildPath $initial.Root 'Work/LocalBuilds'
    [IO.Directory]::CreateDirectory($builds) | Out-Null
    Assert-LocalCandidateNoReparse $initial.Root $builds
    $lockPath = Get-LocalCandidateChildPath $builds 'build.lock'
    $buildLock = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    $runName = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N')
    $run = Get-LocalCandidateChildPath $builds $runName
    [IO.Directory]::CreateDirectory($run) | Out-Null
    $candidate = Get-LocalCandidateChildPath $run 'source'
    if ($initial.HasGitRepo) {
        [void](Invoke-LocalCandidateGit $initial.Root @('worktree', 'add', '--detach', $candidate, $initial.SourceCommit))
    } else {
        [IO.Directory]::CreateDirectory($candidate) | Out-Null
    }
    Assert-LocalCandidateNoReparse $run $candidate

    $initial = Copy-LocalCandidateSource $initial $candidate
    if ($ExpectedSourceDigest -and $initial.SourceDigest -ine $ExpectedSourceDigest) { throw 'The MySQL backup source differs from the frozen candidate source.' }
    $serverBuildDigest = Get-LocalServerBuildDigest $initial.Root $initial
    $snapshot = Get-LocalCandidateSourceState $candidate
    [IO.File]::WriteAllText((Get-LocalCandidateChildPath $run 'source-snapshot.json'),
        ([ordered]@{ Schema = 1; SourceCommit = $initial.SourceCommit; SourceDigest = $initial.SourceDigest; Files = $initial.Files; CandidateDigest = $snapshot.SourceDigest; Deployment = $deployment } | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $buildScript = Get-LocalCandidateChildPath $candidate 'Tool/Build-Source.ps1'
    if (![IO.File]::Exists($buildScript)) { throw 'The current source is missing Tool/Build-Source.ps1.' }
    $shell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    Write-Host ('Building the isolated current source without running tests: ' + $candidate)
    Write-Host '本次编译使用已冻结的源码；构建期间的后续编辑将在下次编译生效。'
    $build = Invoke-LocalCandidateNative $shell @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $buildScript, '-Mode', 'CompileRun') $candidate
    [IO.File]::WriteAllText((Get-LocalCandidateChildPath $run 'build.stdout.log'), $build.Stdout, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Get-LocalCandidateChildPath $run 'build.stderr.log'), $build.Stderr, [Text.UTF8Encoding]::new($false))
    if ($build.Stdout) { Write-Host $build.Stdout.TrimEnd("`r", "`n") }
    if ($build.Stderr) { [Console]::Error.Write($build.Stderr) }
    if ($build.ExitCode -ne 0) { throw ('Candidate compilation failed (exit=' + $build.ExitCode + '). The previous installed artifacts were preserved.') }
    Assert-LocalCandidateBuildReady $snapshot $deployment
    if ($ExpectedSourceDigest) { Assert-LocalCandidateSourceFrozen $initial }
    Assert-LocalCandidateServerStopped $initial.Root

    $candidateArtifacts = Get-LocalCandidateChildPath $candidate 'Server/artifacts'
    $candidateHost = Get-LocalCandidateChildPath $candidateArtifacts 'bin/Serve100.Host/release/Serve100.Host.dll'
    if (![IO.File]::Exists($candidateHost)) { throw 'Candidate compilation did not produce the Release Host DLL.' }
    $hostHash = Get-LocalCandidateFileHash $candidateHost
    $next = Get-LocalCandidateChildPath $initial.Root 'Server'
    $installedArtifacts = Get-LocalCandidateChildPath $next 'artifacts'
    $previousArtifacts = Get-LocalCandidateChildPath $run 'previous-artifacts'
    $failedArtifacts = Get-LocalCandidateChildPath $run 'failed-artifacts'
    $runtime = Get-LocalCandidateChildPath $next 'runtime'
    [IO.Directory]::CreateDirectory($runtime) | Out-Null
    Assert-LocalCandidateNoReparse $next $runtime
    $receiptPath = Get-LocalCandidateChildPath $runtime 'installed-source.json'
    $pendingReceipt = Get-LocalCandidateChildPath $runtime ('.installed-source-' + $runName + '.tmp')
    $previousReceipt = Get-LocalCandidateChildPath $run 'previous-installed-source.json'
    $failedReceipt = Get-LocalCandidateChildPath $run 'failed-installed-source.json'
    $receiptJson = ([ordered]@{ Schema = 1; SourceDigest = $initial.SourceDigest; SourceCommit = $initial.SourceCommit; CandidateDigest = $snapshot.SourceDigest; DeploymentDigest = $deployment.SourceDigest; HostSHA256 = $hostHash; ServerBuildDigest = $serverBuildDigest; ServerArtifacts = @(Get-LocalServerArtifacts $candidate) } | ConvertTo-Json -Depth 6)
    [IO.File]::WriteAllText($pendingReceipt, $receiptJson, [Text.UTF8Encoding]::new($false))
    $oldArtifactsMoved = $false
    $newArtifactsMoved = $false
    $receiptCommitted = $false
    $hadReceipt = [IO.File]::Exists($receiptPath)
    try {
        if ([IO.Directory]::Exists($installedArtifacts)) {
            [IO.Directory]::Move($installedArtifacts, $previousArtifacts)
            $oldArtifactsMoved = $true
        }
        [IO.Directory]::Move($candidateArtifacts, $installedArtifacts)
        $newArtifactsMoved = $true
        $installedHost = Get-LocalCandidateChildPath $installedArtifacts 'bin/Serve100.Host/release/Serve100.Host.dll'
        if ((Get-LocalCandidateFileHash $installedHost) -ne $hostHash) { throw 'Installed Host hash does not match the validated candidate.' }
        Assert-LocalCandidateBuildReady $snapshot $deployment
        if ($ExpectedSourceDigest) { Assert-LocalCandidateSourceFrozen $initial }
        Assert-LocalCandidateServerStopped $initial.Root
        if ($hadReceipt) { [IO.File]::Replace($pendingReceipt, $receiptPath, $previousReceipt, $true) }
        else { [IO.File]::Move($pendingReceipt, $receiptPath) }
        $receiptCommitted = $true
        [Console]::Out.WriteLine($receiptJson)
    } catch {
        $deploymentFailure = $_.Exception.Message
        try {
            if ($receiptCommitted) {
                if ($hadReceipt) { [IO.File]::Replace($previousReceipt, $receiptPath, $failedReceipt, $true) }
                else { [IO.File]::Move($receiptPath, $failedReceipt) }
            }
            if ($newArtifactsMoved) {
                Assert-LocalCandidateNoReparse $next $installedArtifacts
                Assert-LocalCandidateNoReparse $run $failedArtifacts
                [IO.Directory]::Move($installedArtifacts, $failedArtifacts)
            }
            if ($oldArtifactsMoved) {
                Assert-LocalCandidateNoReparse $run $previousArtifacts
                Assert-LocalCandidateNoReparse $next $installedArtifacts
                [IO.Directory]::Move($previousArtifacts, $installedArtifacts)
            }
        } catch {
            throw ('Deployment failed: ' + $deploymentFailure + '; rollback also failed: ' + $_.Exception.Message + '; preserve ' + $run)
        }
        throw ('Deployment failed and the previous installation was restored: ' + $deploymentFailure + '; candidate retained at ' + $run)
    } finally {
        if ([IO.File]::Exists($pendingReceipt)) {
            Assert-LocalCandidateNoReparse $runtime $pendingReceipt
            [IO.File]::Delete($pendingReceipt)
        }
    }
    exit 0
} catch {
    [Console]::Error.WriteLine($_.Exception.Message)
    if ($run) { [Console]::Error.WriteLine('Candidate and diagnostics retained: ' + $run) }
    exit 1
} finally {
    if ($buildLock) { $buildLock.Dispose() }
}
