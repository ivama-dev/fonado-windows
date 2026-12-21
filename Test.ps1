[CmdletBinding()]
param([switch]$SkipDpapi, [switch]$NoRestore, [ValidateSet('Debug','Release')][string]$Configuration = 'Debug')
$ErrorActionPreference = 'Stop'
$suites = @('AccountFlow.Tests','AddressBookSession.Tests','AddressBookImage.Tests','AddressBookNames.Tests','DeviceProfiles.Tests','PhoneData.Tests','FavoriteSync.Tests','CallPull.Tests','TransferPicker.Tests','HistorySync.Tests','Presence.Tests','PresenceLifecycle.Tests','DesktopData.Tests','MicrosoftContacts.Tests','AudioData.Tests')
foreach ($suite in $suites) {
    Write-Output "Running $suite"
    $arguments = @('run','--project',(Join-Path $PSScriptRoot "tests\$suite"),'--configuration',$Configuration)
    if ($NoRestore) { $arguments += '--no-restore' }
    if ($SkipDpapi -and $suite -in @('AccountFlow.Tests','DesktopData.Tests','MicrosoftContacts.Tests')) { $arguments += @('--','--skip-dpapi') }
    & dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "Test suite failed: $suite" }
    Write-Output "Completed $suite"
}
