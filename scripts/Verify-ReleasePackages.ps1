[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $SourceCommit
)

$ErrorActionPreference = 'Stop'
if ($SourceCommit -notmatch '^[0-9a-fA-F]{40}$') { throw 'Expected a full source commit SHA.' }

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ((git -C $repo rev-parse HEAD) -ne $SourceCommit) { throw 'The checked-out source does not match the requested commit.' }
$version = ([xml](Get-Content -Raw "$repo/Directory.Build.props")).Project.PropertyGroup.Version
$packages = "$repo/artifacts/packages"
$repository = 'https://github.com/Htkym/zendiator'
$di = 'Microsoft.Extensions.DependencyInjection.Abstractions/10.0.0'
$expectedDependencies = [ordered]@{
  'Zendiator.Abstractions' = @($di)
  'Zendiator' = @("Zendiator.Abstractions/$version", $di, 'Microsoft.Extensions.Logging.Abstractions/10.0.0')
  'Zendiator.AspNetCore' = @("Zendiator/$version")
  'Zendiator.Testing' = @("Zendiator/$version")
  'Zendiator.CodeFixes' = @()
}

function Assert-PackageAsset($archive, [string]$name, [string]$source) {
  $stream = $archive.GetEntry($name).Open()
  try {
    if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath "$repo/$source" -Algorithm SHA256).Hash) {
      throw "Packaged $name differs from $source in $file"
    }
  } finally { $stream.Dispose() }
}

$files = foreach ($id in $expectedDependencies.Keys) {
  $symbols = $id -in 'Zendiator.Abstractions', 'Zendiator'
  $extensions = if ($symbols) { 'nupkg', 'snupkg' } else { 'nupkg' }
  foreach ($extension in $extensions) {
    $file = Get-Item -LiteralPath "$packages/$id.$version.$extension"
    $archive = [IO.Compression.ZipFile]::OpenRead($file.FullName)
    try {
      $allowedEntries = @("$id.nuspec", '[Content_Types].xml', '_rels/.rels', 'package/services/metadata/core-properties/nuget.psmdcp')
      if ($extension -eq 'snupkg') {
        $allowedEntries += "lib/net10.0/$id.pdb"
      } else {
        $allowedEntries += @('README.md', 'icon.png')
        if ($id -eq 'Zendiator.CodeFixes') {
          $allowedEntries += 'analyzers/dotnet/cs/Zendiator.CodeFixes.dll'
        } else {
          $allowedEntries += "lib/net10.0/$id.dll"
        }
        if ($symbols) { $allowedEntries += @("lib/net10.0/$id.xml", "buildTransitive/$id.targets") }
        if ($id -eq 'Zendiator') {
          $allowedEntries += @('analyzers/dotnet/cs/Zendiator.SourceGenerator.dll', 'buildTransitive/Zendiator.props', 'buildTransitive/Zendiator.Versions.targets')
        }
      }
      $entries = @($archive.Entries.FullName -creplace '^package/services/metadata/core-properties/[0-9a-f]{32}\.psmdcp$', 'package/services/metadata/core-properties/nuget.psmdcp')
      $difference = Compare-Object -CaseSensitive $allowedEntries $entries
      if ($difference) { throw "Missing or unexpected package entries in ${file}: $($difference.InputObject -join ', ')" }
      if ($extension -eq 'snupkg') {
        $pdbStream = [IO.MemoryStream]::new()
        try {
          $entryStream = $archive.GetEntry("lib/net10.0/$id.pdb").Open()
          try { $entryStream.CopyTo($pdbStream) } finally { $entryStream.Dispose() }
          $pdbStream.Position = 0
          $pdb = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($pdbStream, [Reflection.Metadata.MetadataStreamOptions]::LeaveOpen, 0)
          try {
            $pdbReader = $pdb.GetMetadataReader([Reflection.Metadata.MetadataReaderOptions]::Default, $null)
            $sourceLink = $null
            foreach ($handle in $pdbReader.CustomDebugInformation) {
              $row = $pdbReader.GetCustomDebugInformation($handle)
              if ($pdbReader.GetGuid($row.Kind) -eq [guid]'CC110556-A091-4D38-9FEC-25AB9A351A6A') {
                $sourceLink = [Text.Encoding]::UTF8.GetString($pdbReader.GetBlobBytes($row.Value)) | ConvertFrom-Json -AsHashtable
              }
            }
            if (!$sourceLink -or $sourceLink.documents['/_/*'] -ne "https://raw.githubusercontent.com/Htkym/zendiator/$SourceCommit/*") {
              throw "Missing or incorrect Source Link in $file"
            }
            foreach ($document in $pdbReader.Documents) {
              $documentName = $pdbReader.GetString($pdbReader.GetDocument($document).Name)
              if ($documentName -match '^(?:[A-Za-z]:[\\/]|\\\\|/home/|/Users/)') { throw "Machine-local symbol path in $file" }
            }
          } finally { $pdb.Dispose() }
        } finally { $pdbStream.Dispose() }
      }
      $reader = [IO.StreamReader]::new($archive.GetEntry("$id.nuspec").Open())
      try { $metadata = ([xml]$reader.ReadToEnd()).package.metadata } finally { $reader.Dispose() }
      if ($metadata.id -cne $id -or $metadata.version -ne $version -or $metadata.repository.commit -ne $SourceCommit -or
          $metadata.repository.type -ne 'git' -or $metadata.repository.url -ne $repository -or $metadata.projectUrl -ne $repository) {
        throw "Package identity, version or source mismatch in $file"
      }
      if ($extension -eq 'nupkg') {
        if ($metadata.icon -cne 'icon.png' -or $metadata.readme -cne 'README.md' -or $metadata.authors -ne 'tkym' -or
            $metadata.license.type -ne 'expression' -or $metadata.license.InnerText -ne 'MIT' -or
            ($metadata.developmentDependency -eq 'true') -ne ($id -eq 'Zendiator.CodeFixes')) {
          throw "Invalid package metadata in $file"
        }
        $readme = if ($id -eq 'Zendiator.CodeFixes') { 'src/Zendiator.CodeFixes/README.md' } else { 'README.md' }
        Assert-PackageAsset $archive 'README.md' $readme
        Assert-PackageAsset $archive 'icon.png' 'docs/icon/icon.png'
        if ($symbols) { Assert-PackageAsset $archive "buildTransitive/$id.targets" "src/$id/buildTransitive/$id.targets" }
        if ($id -eq 'Zendiator') {
          Assert-PackageAsset $archive 'buildTransitive/Zendiator.Versions.targets' 'src/Zendiator.Abstractions/buildTransitive/Zendiator.Abstractions.targets'
          Assert-PackageAsset $archive 'buildTransitive/Zendiator.props' 'src/Zendiator/buildTransitive/Zendiator.props'
        }
      } elseif ($metadata.packageTypes.packageType.name -ne 'SymbolsPackage') {
        throw "Invalid symbols package metadata in $file"
      }
      $dependencies = @($metadata.SelectNodes(".//*[local-name()='dependency']"))
      $declared = @($dependencies | ForEach-Object { "$($_.id)/$($_.version)" })
      if ((Compare-Object -CaseSensitive $expectedDependencies[$id] $declared) -or
          ($dependencies.Count -gt 0 -and $metadata.dependencies.group.targetFramework -ne 'net10.0')) {
        throw "Unexpected dependencies or versions in $file"
      }
      $frameworks = @($metadata.SelectNodes(".//*[local-name()='frameworkReference']"))
      if ($id -eq 'Zendiator.AspNetCore') {
        if ($frameworks.Count -ne 1 -or $frameworks[0].name -ne 'Microsoft.AspNetCore.App' -or
            $metadata.frameworkReferences.group.targetFramework -ne 'net10.0') {
          throw "Invalid ASP.NET Core framework reference in $file"
        }
      } elseif ($frameworks.Count -ne 0) {
        throw "Unexpected framework references in $file"
      }
    } finally { $archive.Dispose() }
    [ordered]@{ Name = $file.Name; Size = $file.Length; SHA256 = (Get-FileHash $file.FullName -Algorithm SHA256).Hash; Dependencies = @($dependencies | ForEach-Object { [ordered]@{ Id = $_.id; Version = $_.version } }) }
  }
}
$archives = @(Get-ChildItem -LiteralPath $packages -File | Where-Object Extension -In '.nupkg','.snupkg')
if (Compare-Object -CaseSensitive $files.Name $archives.Name) { throw 'Unexpected packages in the release directory.' }
$sourcePaths = git -C $repo ls-files -- 'src/**/*.cs' 'src/**/*.csproj' 'src/**/*.props' 'src/**/*.targets' 'src/**/README.md' 'Directory.Build.props' 'global.json' 'README.md' 'docs/icon/icon.png'
if ($LASTEXITCODE -ne 0) { throw 'Failed to enumerate package sources.' }
$sources = foreach ($path in ($sourcePaths | Sort-Object)) {
  [ordered]@{ Path = $path; SHA256 = (Get-FileHash -LiteralPath "$repo/$path" -Algorithm SHA256).Hash }
}
[ordered]@{ Version = $version; SourceCommit = $SourceCommit; Sources = @($sources); Build = [ordered]@{ Job = $env:GITHUB_JOB; Run = $env:GITHUB_RUN_ID; Attempt = $env:GITHUB_RUN_ATTEMPT }; Verification = 'Pending'; Files = @($files) } |
  ConvertTo-Json -Depth 6 | Set-Content -LiteralPath "$packages/manifest.json"
