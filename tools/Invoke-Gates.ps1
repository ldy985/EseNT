<#
.SYNOPSIS
    The whole verification of the reader in one run: clean build, the default tests, then the explicit sweeps.

.DESCRIPTION
    1. Clean Release build of EseNT.slnx (warnings are errors).
    2. The default tests: only the data in the samples folder.
    3. With a dataset (-Dataset, or the ESENT_DATASET variable): the explicit sweep tests over the full sample set, the
       copies of real databases and the sort-key corpora, then the golden test (every output of the reader over the
       samples and the real databases, as hashes against the recorded baseline).

    The dataset folder holds sample\out, sample\real, sample\golden.sums and review\out\sortkey_corpora (README.md).
    The sweeps report names and counts only; contents of the real databases are never printed.

.EXAMPLE
    .\tools\Invoke-Gates.ps1 -Dataset N:\refs\esent
#>
[CmdletBinding()]
param(
    # The dataset folder; default: the ESENT_DATASET environment variable. Without one, only the default tests run.
    [string] $Dataset = $env:ESENT_DATASET
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Push-Location $repo
try {
    dotnet build EseNT.slnx -c Release --no-incremental -v q
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }

    dotnet test --project src\EseNT.Core.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'default tests failed' }

    if ($Dataset) {
        if (-not (Test-Path -LiteralPath $Dataset -PathType Container)) { throw "dataset folder not found: $Dataset" }
        $env:ESENT_DATASET = $Dataset
        foreach ($sweep in 'Samples_', 'RealDatabases_', 'SortKeyCorpora_', 'Golden_') {
            dotnet test --project src\EseNT.Core.Tests -c Release --no-build --filter-method "*SweepTests.$sweep*" -- -explicit only
            if ($LASTEXITCODE -ne 0) { throw "sweep $sweep failed" }
        }
    }
    else {
        Write-Host 'No dataset: the sweeps were not run.'
    }

    Write-Host 'GATES OK'
}
finally {
    Pop-Location
}
