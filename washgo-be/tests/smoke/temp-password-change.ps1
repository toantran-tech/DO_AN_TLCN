param(
    [string]$BaseUrl='http://localhost:5000',
    [string]$PostgresContainer='washgo_postgres',
    [string]$PostgresUser='postgres',
    [string]$Database='washgo_db'
)
. "$PSScriptRoot/order-security.ps1" -BaseUrl $BaseUrl -PostgresContainer $PostgresContainer -PostgresUser $PostgresUser -Database $Database -HelpersOnly

# LOCAL DEV ONLY: a Shipper created with an issued temporary password must replace it before any business API answers.
# Fixture account: temp-pw-<run>@example.com (removed in finally). The emailed password is never readable, so the
# fixture's hash is swapped for a known one while the requires_password_change flag set by the create flow is kept.
$run=[Guid]::NewGuid().ToString('N').Substring(0,8)
$email="temp-pw-$run@example.com"
$sessions=@{}

function Raw($Method,$Path,$Body,$Token){
    $request=@{UseBasicParsing=$true;Method=$Method;Uri="$BaseUrl$Path";Headers=@{};TimeoutSec=30}
    if($Token){$request.Headers.Authorization="Bearer $Token"}
    if($null -ne $Body){ $request.ContentType='application/json; charset=utf-8'; $request.Body=[Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 10)) }
    try { $r=Invoke-WebRequest @request; return @{Status=[int]$r.StatusCode;Json=($r.Content | ConvertFrom-Json);Text=$r.Content} }
    catch {
        if($null -eq $_.Exception.Response){throw}
        $text=$_.ErrorDetails.Message
        if(!$text){ try { $text=(New-Object IO.StreamReader($_.Exception.Response.GetResponseStream())).ReadToEnd() } catch { } }
        $json=if($text){ try { $text | ConvertFrom-Json } catch { $null } } else { $null }
        return @{Status=[int]$_.Exception.Response.StatusCode;Json=$json;Text=$text}
    }
}
function Check($Condition,$Message){ if(!$Condition){throw $Message} }
function Expect($Response,$Status,$Code,$What){
    Check ($Response.Status -eq $Status) "$What`: expected HTTP $Status, got $($Response.Status) $($Response.Json.meta.code) $($Response.Json.message)"
    if($Code){ Check ($Response.Json.meta.code -eq $Code) "$What`: expected code $Code, got $($Response.Json.meta.code)" }
    $Response
}
function Flag(){ (Sql "SELECT requires_password_change FROM washgo.users WHERE email='$email' AND NOT is_deleted;").Trim() }
function Login($Password='Customer@123'){ Raw Post '/auth/login' @{email=$email;password=$Password} $null }

try {
    $sessions.Merchant=(Call-Api Post '/auth/login' @{email='merchant@washgo.vn';password='Merchant@123'} $null).data
    $customerHash=Sql "SELECT password_hash FROM washgo.users WHERE email='customer@washgo.vn';"

    Write-Output '1. Creating a Shipper issues a temporary password and sets the durable flag'
    $phone="09$(Get-Random -Minimum 10000000 -Maximum 99999999)"
    $created=Raw Post '/shipper' @{clientRequestId=[Guid]::NewGuid().ToString();fullName="Temp Password $run";phone=$phone;email=$email;vehicleType=1;vehiclePlate='59X1-12345'} $sessions.Merchant.accessToken
    Check ($created.Status -in 200,201) "Create Shipper: HTTP $($created.Status) $($created.Json.message)"
    Check ((Flag) -eq 't') 'Shipper creation did not set requires_password_change.'
    Sql "UPDATE washgo.users SET password_hash='$customerHash' WHERE email='$email';" | Out-Null

    Write-Output '2. Login, refresh and /auth/me all report the flag; business APIs answer 403 PasswordChangeRequired'
    $a=(Expect (Login) 200 $null 'Sign in A').Json.data
    $sessions.A=$a
    Check ($a.user.requiresPasswordChange -eq $true -and $a.user.firstLogin -eq $true) 'Login does not report the flag.'
    $b=(Expect (Login) 200 $null 'Sign in B (second sign-in keeps the flag)').Json.data
    $sessions.B=$b
    Check ($b.user.requiresPasswordChange -eq $true -and $b.user.firstLogin -eq $true) 'Second login lost the flag.'
    $me=(Expect (Raw Get '/auth/me' $null $a.accessToken) 200 $null 'GET /auth/me').Json.data
    Check ($me.requiresPasswordChange -eq $true -and $me.firstLogin -eq $true) '/auth/me does not report the flag.'
    $refreshed=(Expect (Raw Post '/auth/refresh-token' @{refreshToken=$b.refreshToken} $null) 200 $null 'Refresh B').Json.data
    $sessions.B=$refreshed
    Check ($refreshed.user.requiresPasswordChange -eq $true -and $refreshed.user.firstLogin -eq $true) 'Refresh does not report the flag.'
    Expect (Raw Post '/shipper-tasks/filter' @{page=1;take=5} $a.accessToken) 403 'PasswordChangeRequired' 'Business API before change' | Out-Null
    Expect (Raw Get '/shipper-profile' $null $a.accessToken) 403 'PasswordChangeRequired' 'Profile API before change' | Out-Null
    Expect (Raw Get '/notification/unread-count' $null $a.accessToken) 403 'PasswordChangeRequired' 'Notifications before change' | Out-Null
    Expect (Raw Get '/auth/sessions' $null $a.accessToken) 200 $null 'Session list stays readable' | Out-Null
    Expect (Raw Get '/auth/security' $null $a.accessToken) 200 $null 'Security summary stays readable' | Out-Null

    Write-Output '3. Failed changes keep the flag (wrong current password, invalid new password, same password)'
    Expect (Raw Post '/auth/change-password' @{currentPassword='Wrong-Password1';newPassword='Washgo2027a';confirmNewPassword='Washgo2027a'} $a.accessToken) 400 $null 'Wrong current password' | Out-Null
    Check ((Flag) -eq 't') 'Wrong current password cleared the flag.'
    Expect (Raw Post '/auth/change-password' @{currentPassword='Customer@123';newPassword='short';confirmNewPassword='short'} $a.accessToken) 400 $null 'Invalid new password' | Out-Null
    Expect (Raw Post '/auth/change-password' @{currentPassword='Customer@123';newPassword='Customer@123';confirmNewPassword='Customer@123'} $a.accessToken) 400 $null 'Same password' | Out-Null
    Check ((Flag) -eq 't') 'A rejected change cleared the flag.'

    Write-Output '4. A successful change clears the flag, keeps the current session and signs out the others even when asked not to'
    Expect (Raw Post '/auth/change-password' @{currentPassword='Customer@123';newPassword='Washgo2027a';confirmNewPassword='Washgo2027a';revokeOtherSessions=$false} $a.accessToken) 200 $null 'Change password' | Out-Null
    Check ((Flag) -eq 'f') 'Successful change kept the flag.'
    Expect (Raw Post '/shipper-tasks/filter' @{page=1;take=5} $a.accessToken) 200 $null 'Business API after change (same session)' | Out-Null
    Expect (Raw Get '/auth/me' $null $sessions.B.accessToken) 401 'SessionRevoked' 'Other session after replacing the temporary password' | Out-Null
    $after=(Expect (Login 'Washgo2027a') 200 $null 'Sign in with the new password').Json.data
    $sessions.C=$after
    Check ($after.user.requiresPasswordChange -eq $false -and $after.user.firstLogin -eq $false) 'Flag still reported after the change.'
    Check (((Sql "SELECT count(*) FROM washgo.audit_logs WHERE resource_id=(SELECT id::text FROM washgo.users WHERE email='$email') AND text(details) LIKE '%Washgo2027a%';").Trim()) -eq '0') 'Audit stored the new password.'

    Write-Output 'PASS: Shipper creation sets requires_password_change; login, refresh and /auth/me report it (firstLogin stays true until changed); business APIs answer 403 PasswordChangeRequired while auth/session APIs stay open; failed changes keep it; a successful change clears it, keeps the current session and revokes the others.'
}
finally {
    foreach($session in $sessions.Values){ if($session){ try { Call-Api Post '/auth/logout' @{refreshToken=$session.refreshToken} $session.accessToken | Out-Null } catch { } } }
    $fixtures="SELECT id FROM washgo.users WHERE email='$email'"
    try { Sql @"
BEGIN;
DELETE FROM washgo.notification_deliveries WHERE user_id IN ($fixtures);
DELETE FROM washgo.notifications WHERE user_id IN ($fixtures);
DELETE FROM washgo.refresh_tokens WHERE user_id IN ($fixtures);
DELETE FROM washgo.otp_codes WHERE user_id IN ($fixtures);
DELETE FROM washgo.shipper_audits WHERE shipper_id IN (SELECT id FROM washgo.shippers WHERE user_id IN ($fixtures));
DELETE FROM washgo.shippers WHERE user_id IN ($fixtures);
DELETE FROM washgo.users WHERE id IN ($fixtures);
COMMIT;
"@ | Out-Null } catch { Write-Warning "Temporary password smoke cleanup failed: $($_.Exception.Message)" }
}
