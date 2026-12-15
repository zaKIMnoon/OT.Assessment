param(
    [string]$BaseUrl = 'http://localhost:5000'
)

$ErrorActionPreference = 'Stop'
$accountId = [guid]::NewGuid().ToString()
$firstId = [guid]::NewGuid().ToString()
$secondId = [guid]::NewGuid().ToString()

function Send-Wager($id, $game, $amount, $created) {
    $body = @{
        wagerId = $id
        accountId = $accountId
        username = 'smoke-test'
        gameName = $game
        provider = 'test-provider'
        amount = $amount
        createdDateTime = $created
    } | ConvertTo-Json
    $response = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$BaseUrl/api/player/casinowager" -ContentType 'application/json' -Body $body
    if ($response.StatusCode -ne 202) { throw "Expected HTTP 202, received $($response.StatusCode)." }
}

Send-Wager $firstId 'older game' 12.5 '2025-01-01T10:00:00Z'
Send-Wager $secondId 'newer game' 25.25 '2025-01-02T10:00:00Z'
Send-Wager $firstId 'older game' 12.5 '2025-01-01T10:00:00Z'

$deadline = [DateTime]::UtcNow.AddSeconds(30)
do {
    $page = Invoke-RestMethod "$BaseUrl/api/player/$accountId/casino?page=1&pageSize=1"
    if ($page.total -eq 2) { break }
    Start-Sleep -Milliseconds 500
} while ([DateTime]::UtcNow -lt $deadline)

if ($page.total -ne 2 -or $page.totalPages -ne 2 -or $page.data[0].wagerId -ne $secondId) {
    throw 'Timed out or the first page did not contain the expected most recent wager.'
}
$secondPage = Invoke-RestMethod "$BaseUrl/api/player/$accountId/casino?page=2&pageSize=1"
if ($secondPage.data.Count -ne 1 -or $secondPage.data[0].wagerId -ne $firstId) {
    throw 'The second page did not contain the expected older wager.'
}
$top = Invoke-RestMethod "$BaseUrl/api/player/topSpenders?count=1000"
$top = @($top)
for ($i = 1; $i -lt $top.Count; $i++) {
    if ($top[$i - 1].totalAmountSpend -lt $top[$i].totalAmountSpend) {
        throw 'Top spenders were not ordered highest to lowest.'
    }
}
$player = $top | Where-Object { $_.accountId -eq $accountId }
if ($player -and $player.totalAmountSpend -ne 37.75) {
    throw 'The test player total did not match the two distinct wagers.'
}
Write-Output "Smoke checks passed for account $accountId. Test records remain in the database."
