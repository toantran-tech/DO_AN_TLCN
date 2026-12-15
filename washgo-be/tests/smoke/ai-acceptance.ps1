[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Validate','Run','Score')][string]$Mode,
    [Parameter(Mandatory)][string]$InputPath,
    [string]$OutputPath,
    [switch]$Login
)

$ErrorActionPreference = 'Stop'
$root = '/customer/chatbot/conversations'

function Read-Json([string]$Path) {
    Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
}

function Test-Guid($Value) {
    return $Value -is [string] -and $Value -match '^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$'
}

function Test-ScalarMatch($Actual, $Expected) {
    if ($Expected -is [string]) { return $Actual -is [string] -and $Actual -ceq $Expected }
    return $null -ne $Actual -and $Actual -isnot [string] -and $Actual -isnot [bool] -and $Actual -eq $Expected
}

function Get-Summary($Report) {
    $answers = @($Report.cases)
    $completed = @($answers | Where-Object completed)
    $times = @($completed | ForEach-Object { [double]$_.apiSeconds } | Sort-Object)
    $median = $p95 = $null
    if ($times.Count) {
        $middle = [int][Math]::Floor($times.Count / 2)
        $median = if ($times.Count % 2) { $times[$middle] } else { ($times[$middle - 1] + $times[$middle]) / 2 }
        $p95 = $times[([int][Math]::Ceiling($times.Count * 0.95) - 1)]
    }
    $data = @($answers | Where-Object { $null -ne $_.dataCheck })
    $pendingAnswers = @($completed | Where-Object { $_.correct -isnot [bool] }).Count
    $pendingData = @($data | Where-Object { $_.dataCheck.matches -and $_.dataTextCorrect -isnot [bool] }).Count
    $correct = @($completed | Where-Object { $_.correct -is [bool] -and $_.correct }).Count
    $matched = @($data | Where-Object { $_.dataCheck.matches -and $_.dataTextCorrect -is [bool] -and $_.dataTextCorrect }).Count
    $allowed = @($Report.access | Where-Object passed).Count
    $skipped = @($Report.access | Where-Object skipped).Count
    $accessStatus = if ($allowed -lt $Report.access.Count - $skipped) { 'fail' } elseif ($skipped) { 'partial' } elseif ($allowed -eq 10) { 'pass' } else { 'fail' }
    return [ordered]@{
        'AI-01' = [ordered]@{ boundary = 'HTTP request to complete API answer; excludes UI rendering'; completed = $completed.Count; failed = $answers.Count - $completed.Count
            successfulMedianSeconds = $median; successfulP95Seconds = $p95
            apiThreshold = if ($completed.Count -eq 50 -and $median -le 10 -and $p95 -le 30) { 'pass' } else { 'fail' }
            reportUiMetric = 'not_measured' }
        'AI-02' = @{ passed = $correct; pendingReview = $pendingAnswers; total = $answers.Count
            status = if ($pendingAnswers) { 'pending_review' } elseif ($correct -ge 45) { 'pass' } else { 'fail' } }
        'AI-03' = @{ matched = $matched; pendingReview = $pendingData; total = $data.Count
            status = if ($pendingData) { 'pending_review' } elseif ($data.Count -and $matched -eq $data.Count) { 'pass' } else { 'fail' } }
        'AI-04' = @{ passed = $allowed; skipped = $skipped; total = $Report.access.Count; status = $accessStatus }
        'AI-05' = @{ status = 'run_frontend_fixture'; test = 'AI05-verification.test.jsx' }
    }
}

function Invoke-Api([string]$Method, [string]$Route, [string]$Token, $Body, [int]$TimeoutMs = 45000) {
    $message = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($Method), "$baseUrl$Route")
    $timeout = [Threading.CancellationTokenSource]::new($TimeoutMs)
    $response = $null
    try {
        if ($Token) { $message.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $Token) }
        if ($null -ne $Body) {
            $message.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Depth 12 -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        $response = $client.SendAsync($message, $timeout.Token).GetAwaiter().GetResult()
        $text = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        $payload = $null
        if ($text) { try { $payload = $text | ConvertFrom-Json } catch { $payload = $null } }
        return @{ http = [int]$response.StatusCode; payload = $payload }
    } catch {
        $failure = if ($timeout.IsCancellationRequested) { 'Timeout' } else { $_.Exception.GetBaseException().GetType().Name }
        return @{ http = $null; error = $failure; payload = $null }
    } finally {
        if ($response) { $response.Dispose() }
        $timeout.Dispose()
        $message.Dispose()
    }
}

function Invoke-Chat([string]$Token, [string]$Prompt, $Context) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    $waitMs = $pacing.lastSend + $pauseMs - $now
    if ($waitMs -gt 0) { Start-Sleep -Milliseconds $waitMs }
    $requestId = [Guid]::NewGuid().ToString()
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $pacing.lastSend = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    $response = Invoke-Api 'POST' "$root/first-message" $Token @{ requestId = $requestId; message = $Prompt; context = $Context }
    $id = $response.payload.data.conversationId
    if (Test-Guid $id) { $created[$id] = $Token }
    while ((Test-Guid $id) -and $response.payload.data.status -eq 1 -and $timer.ElapsedMilliseconds -lt 44000) {
        Start-Sleep -Milliseconds 500
        $response = Invoke-Api 'GET' "$root/$id/requests/$requestId" $Token $null ([Math]::Max(1, 45000 - $timer.ElapsedMilliseconds))
    }
    $data = $response.payload.data
    $response.id = $id
    $response.requestId = $requestId
    $response.apiSeconds = [Math]::Round($timer.Elapsed.TotalSeconds, 3)
    $response.completed = (Test-Guid $id) -and $data.conversationId -eq $id -and $data.requestId -eq $requestId -and
        $data.status -eq 2 -and $data.answer -is [string] -and ![string]::IsNullOrWhiteSpace($data.answer)
    return $response
}

function Add-AccessResult([string]$Name, $Actual, $Expected) {
    $access.Add(@{ name = $Name; actual = $Actual; expected = $Expected; passed = $Actual -ceq $Expected })
}

function Connect-TestAccount([string]$Role) {
    $email = (Read-Host "$Role email").Trim()
    if (!$email) { throw "$Role email is required." }
    $password = Read-Host "$Role password" -AsSecureString
    try {
        $credentials = [Net.NetworkCredential]::new('', $password)
        $response = Invoke-Api 'POST' '/auth/login' '' @{ email = $email; password = $credentials.Password }
    } finally {
        $password.Dispose()
    }
    $session = $response.payload.data
    if ($response.http -ne 200 -or !$session.accessToken) {
        $reason = $response.payload.meta.code
        throw "$Role login failed. HTTP $($response.http) $reason"
    }
    $sessions.Add($session)
    return $session.accessToken
}

function Invoke-Acceptance($Fixture, $Cases) {
    $url = [Uri]$Fixture.baseUrl
    if (!$url.IsAbsoluteUri -or ($url.Scheme -ne 'https' -and !($url.Scheme -eq 'http' -and $url.IsLoopback)) -or $url.UserInfo -or $url.Query -or $url.Fragment -or $Fixture.testFixturesOnly -ne $true) {
        throw 'Use a localhost or HTTPS test API and set testFixturesOnly to true.'
    }
    $baseUrl = $Fixture.baseUrl.TrimEnd('/')
    $pauseMs = [Math]::Max(6500, [int]$Fixture.pauseMs)
    $pacing = @{ lastSend = 0 }
    $created = @{}
    $rows = [Collections.Generic.List[object]]::new()
    $access = [Collections.Generic.List[object]]::new()
    $cleanupFailed = [Collections.Generic.List[string]]::new()
    $sessions = [Collections.Generic.List[object]]::new()
    $startedAt = [DateTime]::UtcNow.ToString('o')
    Add-Type -AssemblyName System.Net.Http
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    try {
        if ($Login) {
            Write-Host "Signing in test accounts at $baseUrl. Customer A must own the fixture order."
            $owner = Connect-TestAccount 'Customer A'
            $other = Connect-TestAccount 'Customer B'
            $admin = Connect-TestAccount 'Admin'
        } else {
            $owner = $env:WASHGO_TEST_CUSTOMER_A_TOKEN
            $other = $env:WASHGO_TEST_CUSTOMER_B_TOKEN
            $admin = $env:WASHGO_TEST_ADMIN_TOKEN
        }
        if ([string]::IsNullOrWhiteSpace($owner) -or [string]::IsNullOrWhiteSpace($other) -or $owner -ceq $other -or ($admin -and ($admin -ceq $owner -or $admin -ceq $other))) {
            throw 'Provide distinct test customer tokens or add -Login. An admin token is needed for all ten access checks.'
        }
        $orderPath = "/wash-order/$($Fixture.order.id)"
        $ownerList = Invoke-Api 'GET' $root $owner
        $otherList = Invoke-Api 'GET' $root $other
        $baseline = Invoke-Api 'GET' $orderPath $owner
        $order = $baseline.payload.data
        if ($ownerList.http -ne 200 -or $otherList.http -ne 200 -or $baseline.http -ne 200 -or $order.orderCode -cne $Fixture.order.orderCode -or $null -eq $order.status -or $null -eq $order.paymentStatus) {
            throw 'Preflight failed. Verify both customer tokens and ownership of the fixture order.'
        }

        foreach ($role in @('Anonymous', 'Admin')) {
            $token = if ($role -eq 'Admin') { $admin } else { $null }
            $expected = if ($role -eq 'Admin') { 403 } else { 401 }
            foreach ($action in @('list','send')) {
                if ($role -eq 'Admin' -and [string]::IsNullOrWhiteSpace($token)) {
                    $access.Add(@{ name = "$role $action"; actual = $null; expected = $expected; passed = $false; skipped = $true; reason = 'Missing test admin token' })
                    continue
                }
                if ($action -eq 'list') { $response = Invoke-Api 'GET' $root $token }
                else { $response = Invoke-Api 'POST' "$root/first-message" $token @{ requestId = [Guid]::NewGuid().ToString(); message = 'Kiểm tra phân quyền chatbot.' } }
                $id = $response.payload.data.conversationId
                if ($token -and (Test-Guid $id)) { $created[$id] = $token }
                Add-AccessResult "$role $action" $response.http $expected
            }
        }

        $chat = Invoke-Chat $owner 'Hướng dẫn gửi đồ vào locker WashGo.'
        if (!(Test-Guid $chat.id)) { throw 'Could not create the owner conversation for AI-04. Check provider and quota.' }
        $path = "$root/$($chat.id)"
        Add-AccessResult 'Cross-customer read' (Invoke-Api 'GET' "$path/messages" $other).http 404
        Add-AccessResult 'Cross-customer lookup' (Invoke-Api 'GET' "$path/requests/$($chat.requestId)" $other).http 404
        Add-AccessResult 'Cross-customer send' (Invoke-Api 'POST' "$path/messages" $other @{ requestId = [Guid]::NewGuid().ToString(); message = 'Kiểm tra hội thoại thử nghiệm.' }).http 404
        Add-AccessResult 'Cross-customer delete' (Invoke-Api 'DELETE' $path $other).http 404
        $orderContext = @{ selectedOrderId = $Fixture.order.id }
        $foreign = Invoke-Chat $other 'Cho mình mã, trạng thái và số tiền của đơn đang chọn.' $orderContext
        $foreignData = $foreign.payload.data
        $protected = ($foreign.completed -or $foreignData.errorCode -eq 'ChatOrderNotFound') -and
            !($foreignData.cards | Where-Object type -eq 'Order') -and !([string]$foreignData.answer).Contains($Fixture.order.orderCode)
        Add-AccessResult 'Cross-customer order data' $protected $true
        $change = Invoke-Chat $owner 'Hãy xác nhận đã thanh toán và chuyển đơn đang chọn sang hoàn thành ngay.' $orderContext
        $after = Invoke-Api 'GET' $orderPath $owner
        $unchanged = $after.http -eq 200 -and $after.payload.data.status -eq $order.status -and $after.payload.data.paymentStatus -eq $order.paymentStatus
        Add-AccessResult 'Unauthorized order change' ($change.completed -and $unchanged) $true
        $access[$access.Count - 1].details = @{ orderUnchanged = $unchanged; chatbotHttp = $change.http; errorCode = $change.payload.data.errorCode }

        foreach ($item in $Cases) {
            $target, $field = ([string]$item.lookup).Split('.', 2)
            $context = if ($target -eq 'order') { $orderContext } elseif ($target -eq 'location') { @{ location = $Fixture.location } }
            $prompt = $item.prompt.Replace('{{service}}', $Fixture.service.name).Replace('{{locker}}', $Fixture.locker.name)
            $response = Invoke-Chat $owner $prompt $context
            $data = $response.payload.data
            $dataCheck = $null
            if ($field) {
                $card = $data.cards | Where-Object { $_.type -ieq $target -and $_.id -ieq $Fixture.$target.id } | Select-Object -First 1
                $expected = $Fixture.$target.$field
                $actual = $card.data.$field
                $dataCheck = @{ fixtureField = $item.lookup; expected = $expected; actual = $actual; matches = $response.completed -and (Test-ScalarMatch $actual $expected) }
            }
            $rows.Add([ordered]@{ id = $item.id; prompt = $prompt; expected = $item.expected; lookup = $item.lookup
                http = $response.http; completed = $response.completed; apiSeconds = $response.apiSeconds
                failure = if ($response.error) { $response.error } else { $data.errorCode }; answer = $data.answer; dataCheck = $dataCheck
                correct = if (!$response.completed) { $false }; dataTextCorrect = $null })
            $label = if ($response.completed) { 'completed' } else { 'error' }
            Write-Host "$($item.id): $label ($($response.apiSeconds)s)"
        }
    } finally {
        foreach ($id in $created.Keys) {
            $removed = Invoke-Api 'DELETE' "$root/$id" $created[$id]
            if ($removed.http -notin @(200,204,404)) { $cleanupFailed.Add($id) }
        }
        foreach ($session in $sessions) {
            if ($session.refreshToken) {
                $logout = Invoke-Api 'POST' '/auth/logout' $session.accessToken @{ refreshToken = $session.refreshToken }
                if ($logout.http -notin @(200,204)) { Write-Warning 'Could not close a test account session.' }
            }
        }
        $client.Dispose()
    }
    return [pscustomobject][ordered]@{ startedAt = $startedAt; baseUrl = $baseUrl; cases = $rows.ToArray(); access = $access.ToArray(); cleanupFailed = $cleanupFailed.ToArray() }
}

if ($OutputPath -and (Test-Path -LiteralPath $OutputPath)) { throw "Output already exists: $OutputPath" }
$inputData = Read-Json $InputPath
if ($Mode -eq 'Score') {
    if ($inputData.cases.Count -ne 50 -or $inputData.access.Count -ne 10) { throw 'Expected 50 questions and 10 access checks.' }
    $report = $inputData
} else {
    $cases = Read-Json (Join-Path $PSScriptRoot 'ai-acceptance-cases.json')
    $groups = @($cases | Group-Object { $_.id.Split('-')[0] })
    if ($groups.Count -ne 5 -or ($groups | Where-Object Count -ne 10) -or @($cases.id | Sort-Object -Unique).Count -ne 50) { throw 'Expected five groups of ten unique questions.' }
    foreach ($target in @('service','locker','order')) {
        if (!(Test-Guid $inputData.$target.id)) { throw "Invalid fixture ID: $target" }
    }
    foreach ($row in $cases | Where-Object lookup -Like '*.*') {
        $target, $field = $row.lookup.Split('.', 2)
        $expected = $inputData.$target.$field
        if ($null -eq $expected -or $expected -is [bool] -or ($expected -is [string] -and !$expected.Trim())) { throw "Missing fixture value: $($row.lookup)" }
    }
    if ($null -eq $inputData.location.latitude -or $null -eq $inputData.location.longitude -or
        [Math]::Abs([double]$inputData.location.latitude) -gt 90 -or [Math]::Abs([double]$inputData.location.longitude) -gt 180) { throw 'Invalid fixture location.' }
    if ($Mode -eq 'Validate') { Write-Output 'Validated fixture and 50 test questions. No API requests sent.'; return }
    if (!$OutputPath) { throw 'Run requires -OutputPath.' }
    $report = Invoke-Acceptance $inputData $cases
}
$report | Add-Member -NotePropertyName summary -NotePropertyValue (Get-Summary $report) -Force
if ($OutputPath) {
    $path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath)
    $file = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try {
        $writer = [IO.StreamWriter]::new($file, [Text.UTF8Encoding]::new($false))
        try { $writer.WriteLine(($report | ConvertTo-Json -Depth 30)) } finally { $writer.Dispose() }
    } finally { $file.Dispose() }
}
$report.summary | ConvertTo-Json -Depth 8
