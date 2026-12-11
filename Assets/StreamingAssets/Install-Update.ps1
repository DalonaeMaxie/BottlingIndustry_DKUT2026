param(
	[Parameter(Mandatory = $true)][string]$ArchivePath,
	[Parameter(Mandatory = $true)][string]$InstallPath,
	[Parameter(Mandatory = $true)][string]$ExecutablePath,
	[Parameter(Mandatory = $true)][int]$WaitForProcessId
)

$ErrorActionPreference = 'Stop'
$installRoot = [System.IO.Path]::GetFullPath($InstallPath).TrimEnd('\')
$archivePath = [System.IO.Path]::GetFullPath($ArchivePath)
$executablePath = [System.IO.Path]::GetFullPath($ExecutablePath)
$tempRoot = [System.IO.Path]::GetTempPath()
$extractPath = Join-Path $tempRoot ('BottlingIndustry-Update-' + [guid]::NewGuid().ToString('N'))
$backupPath = Join-Path $tempRoot ('BottlingIndustry-Backup-' + [guid]::NewGuid().ToString('N'))
$installPrefix = $installRoot + '\'
$modifiedFiles = @{}
$createdFiles = @{}

try {
	Write-Output 'Waiting for the app to close...'
	$deadline = [DateTime]::UtcNow.AddMinutes(5)
	while (Get-Process -Id $WaitForProcessId -ErrorAction SilentlyContinue) {
		if ([DateTime]::UtcNow -gt $deadline) {
			throw 'The app did not close in time. Close it and run the update again.'
		}
		Start-Sleep -Seconds 1
	}

	if (-not (Test-Path -LiteralPath $archivePath -PathType Leaf)) {
		throw 'The downloaded update archive could not be found.'
	}
	if (-not (Test-Path -LiteralPath $installRoot -PathType Container)) {
		throw 'The installed app folder could not be found.'
	}

	New-Item -ItemType Directory -Path $extractPath | Out-Null
	New-Item -ItemType Directory -Path $backupPath | Out-Null
	Add-Type -AssemblyName System.IO.Compression.FileSystem
	$archive = [System.IO.Compression.ZipFile]::OpenRead($archivePath)
	try {
		$rootPrefix = $extractPath.TrimEnd('\') + '\'
		foreach ($entry in $archive.Entries) {
			$relativePath = $entry.FullName.Replace('/', '\')
			if ([System.IO.Path]::IsPathRooted($relativePath) -or $relativePath -match '(^|\\)\.\.(\\|$)') {
				throw 'The update archive contains an unsafe file path.'
			}
			$destinationPath = [System.IO.Path]::GetFullPath((Join-Path $extractPath $relativePath))
			if (-not $destinationPath.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
				throw 'The update archive contains a file outside the extraction folder.'
			}
		}
	}
	finally {
		$archive.Dispose()
	}

	[System.IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $extractPath)
	Write-Output 'Installing update files...'

	foreach ($file in Get-ChildItem -LiteralPath $extractPath -File -Recurse) {
		$relativePath = $file.FullName.Substring($extractPath.TrimEnd('\').Length + 1)
		$destinationPath = [System.IO.Path]::GetFullPath((Join-Path $installRoot $relativePath))
		if (-not $destinationPath.StartsWith($installPrefix, [System.StringComparison]::OrdinalIgnoreCase)) {
			throw 'An update file resolved outside the installed app folder.'
		}
		$destinationDirectory = [System.IO.Path]::GetDirectoryName($destinationPath)
		New-Item -ItemType Directory -Path $destinationDirectory -Force | Out-Null
		if (Test-Path -LiteralPath $destinationPath -PathType Leaf) {
			if (-not $modifiedFiles.ContainsKey($destinationPath)) {
				$backupFile = Join-Path $backupPath $relativePath
				New-Item -ItemType Directory -Path ([System.IO.Path]::GetDirectoryName($backupFile)) -Force | Out-Null
				Copy-Item -LiteralPath $destinationPath -Destination $backupFile -Force
				$modifiedFiles[$destinationPath] = $backupFile
			}
		}
		else {
			$createdFiles[$destinationPath] = $true
		}
		Copy-Item -LiteralPath $file.FullName -Destination $destinationPath -Force
	}

	Write-Output 'Update installed. Restarting the app...'
	Start-Process -FilePath $executablePath -WorkingDirectory $installRoot
	Remove-Item -LiteralPath $archivePath -Force
	Remove-Item -LiteralPath $extractPath -Recurse -Force
	Remove-Item -LiteralPath $backupPath -Recurse -Force
}
catch {
	$installError = $_
	foreach ($destinationPath in $createdFiles.Keys) {
		Remove-Item -LiteralPath $destinationPath -Force -ErrorAction SilentlyContinue
	}
	foreach ($destinationPath in $modifiedFiles.Keys) {
		Copy-Item -LiteralPath $modifiedFiles[$destinationPath] -Destination $destinationPath -Force -ErrorAction SilentlyContinue
	}
	if (Test-Path -LiteralPath $executablePath -PathType Leaf) {
		Start-Process -FilePath $executablePath -WorkingDirectory $installRoot -ErrorAction SilentlyContinue
	}
	Write-Error $installError
	Write-Output 'The update was rolled back where possible. Press Enter to close this window.'
	[void](Read-Host)
}
finally {
	if (Test-Path -LiteralPath $extractPath) {
		Remove-Item -LiteralPath $extractPath -Recurse -Force -ErrorAction SilentlyContinue
	}
	if (Test-Path -LiteralPath $backupPath) {
		Remove-Item -LiteralPath $backupPath -Recurse -Force -ErrorAction SilentlyContinue
	}
}
