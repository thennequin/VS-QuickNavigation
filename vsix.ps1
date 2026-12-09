function Vsix-ChangeBuildNumber {
	param(
		[int]$BuildNumber = -1
	)

	$manifestFilePath = (Resolve-Path ".\VS-QuickNavigation\source.extension.vsixmanifest").Path
	$assemblyFilePath = (Resolve-Path ".\VS-QuickNavigation\Properties\AssemblyInfo.cs").Path

	if ($BuildNumber -lt 0) {
		$parsed = 0
		if ($env:GITHUB_RUN_NUMBER -and [int]::TryParse($env:GITHUB_RUN_NUMBER, [ref]$parsed)) {
			$BuildNumber = $parsed
		}
		elseif ($env:APPVEYOR_BUILD_NUMBER -and [int]::TryParse($env:APPVEYOR_BUILD_NUMBER, [ref]$parsed)) {
			$BuildNumber = $parsed
		}
		elseif ($env:APPVEYOR_BUILD_VERSION -and [int]::TryParse($env:APPVEYOR_BUILD_VERSION, [ref]$parsed)) {
			$BuildNumber = $parsed
		}
		else {
			$BuildNumber = 0
		}
	}

	# Updating manifest build version
	"Updating manifest build version..." | Write-Host

	$manifestContent = Get-Content $manifestFilePath
	$manifestXml = [xml]$manifestContent

	[Version]$version = $manifestXml.PackageManifest.Metadata.Identity.Version
	$version = New-Object Version ([int]$version.Major),([int]$version.Minor),$BuildNumber
	$manifestXml.PackageManifest.Metadata.Identity.Version = [string]$version
	"New version is " + $manifestXml.PackageManifest.Metadata.Identity.Version | Write-Host

	$manifestXml.Save($manifestFilePath)

	# Updating assembly build version
	"Updating assembly build version..." | Write-Host

	$assemblyContent = Get-Content $assemblyFilePath -Raw
	$assemblyContent = $assemblyContent -replace "public const string Version = ""(\d+\.\d+(?:\.\d+)*)""", "public const string Version = ""$version"""
	Set-Content -Path $assemblyFilePath -Value $assemblyContent -NoNewline

	if (Get-Command Update-AppveyorBuild -ErrorAction SilentlyContinue) {
		"Update AppVeyor version..." | Write-Host
		Update-AppveyorBuild -Version $version | Out-Null
	}

	if ($env:GITHUB_OUTPUT) {
		"version=$version" | Out-File -FilePath $env:GITHUB_OUTPUT -Encoding utf8 -Append
	}

	"Version changed" | Write-Host
}
