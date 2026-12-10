param(
    [string]$BaseUrl='http://localhost:5000',
    [string]$PostgresContainer='washgo_postgres',
    [string]$PostgresUser='postgres',
    [string]$Database='washgo_db'
)
. "$PSScriptRoot/order-security.ps1" -BaseUrl $BaseUrl -PostgresContainer $PostgresContainer -PostgresUser $PostgresUser -Database $Database -HelpersOnly

# LOCAL DEV ONLY: terms of service shown on the first login, stored per account (not per device).
# A fresh Customer is cloned from the seed Customer; a test terms version is published and removed afterwards.
$sessions=@{}; $testVersion=$null
$run=[Guid]::NewGuid().ToString('N').Substring(0,8)
$customerB=[Guid]::NewGuid(); $email="terms-c-$run@example.com"

function Login-Customer { $s=(Call-Api Post '/auth/login' @{email=$email;password='Customer@123'} $null).data; $sessions["C$([Guid]::NewGuid())"]=$s; $s }

try {
    foreach($role in @('Admin','Merchant')){
        $sessions[$role]=(Call-Api Post '/auth/login' @{email="$($role.ToLower())@washgo.vn";password="${role}@123"} $null).data
    }
    $admin=$sessions.Admin.accessToken
    $seedCustomer=Sql "SELECT id FROM washgo.users WHERE email='customer@washgo.vn';"
    Sql @"
INSERT INTO washgo.users SELECT (jsonb_populate_record(NULL::washgo.users,to_jsonb(u)||jsonb_build_object(
'id','$customerB','email','$email','phone',NULL,'auth_provider',1,'provider_id',NULL,'is_active',true,'last_login_at',NULL))).* FROM washgo.users u WHERE id='$seedCustomer';
INSERT INTO washgo.customers SELECT (jsonb_populate_record(NULL::washgo.customers,to_jsonb(c)||jsonb_build_object('user_id','$customerB'))).* FROM washgo.customers c WHERE user_id='$seedCustomer';
"@ | Out-Null

    Write-Output '1. Public policy: version, content, effective date and the rules in force'
    $pub=(Call-Api Get '/policy/current' $null $null).data
    if(!$pub.terms.version -or !$pub.terms.content -or !$pub.terms.effectiveFrom -or !$pub.serverNow){throw 'Public terms incomplete.'}
    # Startup bootstrap (every environment, also with Seeding:Enabled=false) keeps a version in force; served = latest in force.
    $inForce=(Sql "SELECT version FROM washgo.terms_policies WHERE effective_from <= now() ORDER BY effective_from DESC, created_at DESC LIMIT 1;").Trim()
    if(!$inForce -or $inForce -ne $pub.terms.version){throw "No terms version in force or /policy/current serves '$($pub.terms.version)' instead of '$inForce'."}
    $settings=(Call-Api Get '/system-setting' $null $admin).data
    if($pub.rules.depositWindowMinutes -ne $settings.depositWindowMinutes -or $pub.rules.cancelDepositedPercent -ne $settings.cancelDepositedPercent -or $pub.rules.storageFeePerDay -ne $settings.storageFeePerDay -or $pub.rules.unpaidStorageAfterDays -ne 7){throw 'Rules differ from system settings.'}
    # Translations belong to the served version: vi mirrors title/content, en only when this version has an approved English text.
    if($pub.terms.defaultLocale -ne 'vi' -or $pub.terms.translations.vi.title -ne $pub.terms.title -or $pub.terms.translations.vi.content -ne $pub.terms.content){throw 'Vietnamese translation does not mirror the served terms.'}
    $dbEn=(Sql "SELECT coalesce(title_en,'') FROM washgo.terms_policies WHERE version='$($pub.terms.version)';").Trim()
    if([bool]$dbEn -ne [bool]$pub.terms.translations.en -or ($dbEn -and $pub.terms.translations.en.title -ne $dbEn)){throw 'English translation does not match the stored version.'}
    if(($pub.terms.availableLocales -join ',') -ne $(if($dbEn){'vi,en'}else{'vi'})){throw "availableLocales wrong: $($pub.terms.availableLocales -join ',')"}
    if($pub.terms.id -eq '7e2a5000-0000-4000-8000-000000000001' -and $pub.terms.translations.en.title -ne 'WashGo terms of service'){throw 'Approved baseline is served without its English translation.'}
    $version=$pub.terms.version

    Write-Output '2. First login flags the account; the flag stays until the terms are accepted'
    $first=Login-Customer
    if(!$first.user.firstLogin -or !$first.user.requiresTermsAcceptance -or $first.user.termsVersion -ne $version){throw 'First login flags wrong.'}
    $second=Login-Customer
    if($second.user.firstLogin -or !$second.user.requiresTermsAcceptance){throw 'Second login flags wrong.'}
    $customer=$second.accessToken
    $view=(Call-Api Get '/policy/customer' $null $customer).data
    if($view.accepted -or !$view.requiresAcceptance -or $view.acceptedAt){throw 'Customer view before acceptance wrong.'}
    Assert-Status 403 Get '/policy/customer' $null $admin
    if($sessions.Merchant.user.requiresTermsAcceptance){throw 'Merchant asked to accept customer terms.'}

    Write-Output '3. Acknowledge: wrong version rejected, replay stores one row, every device sees it'
    Assert-Status 400 Post '/policy/customer/acknowledge' @{version="0.0-$run"} $customer
    $ack=Call-Api Post '/policy/customer/acknowledge' @{version=$version} $customer
    if(!$ack.message -or !$ack.data.accepted -or !$ack.data.acceptedAt -or $ack.data.acceptedVersion -ne $version){throw 'Acknowledge failed.'}
    Call-Api Post '/policy/customer/acknowledge' @{version=$version} $first.accessToken | Out-Null
    if((Sql "SELECT count(*) FROM washgo.terms_acceptances WHERE user_id='$customerB';") -ne '1'){throw 'Replay created another acceptance.'}
    if(!(Sql "SELECT ip_address FROM washgo.terms_acceptances WHERE user_id='$customerB';")){throw 'Audit IP missing.'}
    $third=Login-Customer
    if($third.user.requiresTermsAcceptance -or (Call-Api Get '/auth/me' $null $first.accessToken).data.requiresTermsAcceptance){throw 'Accepted terms still required on another session.'}

    Write-Output '4. New version from the Admin asks the Customer again'
    Assert-Status 403 Post '/policy/' @{version="t$run";title='x';content='x'} $customer
    Assert-Status 400 Post '/policy/' @{version=$version;title='Dup';content='Dup';titleEn='Dup';contentEn='Dup'} $admin
    Assert-Status 400 Post '/policy/' @{version="t$run";title='Smoke';content='Smoke'} $admin
    Assert-Status 400 Post '/policy/' @{version="t$run";title='Smoke';content='Smoke';titleEn=' ';contentEn='Smoke EN'} $admin
    Assert-Status 400 Post '/policy/' @{version="t$run";title='';content=''} $admin
    $testVersion="t$run"
    $pubNew=Call-Api Post '/policy/' @{version=$testVersion;title="Smoke terms $run";content='Smoke terms content';titleEn=" Smoke terms EN $run ";contentEn='Smoke terms content EN'} $admin
    if(!$pubNew.message -or $pubNew.data.version -ne $testVersion){throw 'Publish failed.'}
    if($pubNew.data.translations.en.title -ne "Smoke terms EN $run" -or $pubNew.data.translations.en.content -ne 'Smoke terms content EN' -or ($pubNew.data.availableLocales -join ',') -ne 'vi,en'){throw 'Published English translation missing.'}
    if(@((Call-Api Get '/policy/versions' $null $admin).data | Where-Object { $_.version -eq $testVersion }).Count -ne 1){throw 'Version list missing the new version.'}
    $again=(Call-Api Get '/policy/customer' $null $customer).data
    if($again.accepted -or $again.terms.version -ne $testVersion -or $again.acceptedVersion -ne $version){throw 'New version not required.'}
    if($again.terms.translations.en.title -ne "Smoke terms EN $run" -or $again.terms.translations.vi.title -ne "Smoke terms $run"){throw 'Customer view does not carry both texts of the new version.'}
    # A version without an approved English text exposes en = null (client falls back to vi), never another version's text.
    Sql "UPDATE washgo.terms_policies SET title_en=NULL, content_en=NULL WHERE version='$testVersion';" | Out-Null
    $noEn=(Call-Api Get '/policy/current' $null $null).data.terms
    if($noEn.version -ne $testVersion -or $null -ne $noEn.translations.en -or ($noEn.availableLocales -join ',') -ne 'vi'){throw 'Missing translation not reported as en = null.'}
    if(!(Login-Customer).user.requiresTermsAcceptance){throw 'Login does not ask for the new version.'}
    $ackEn=Call-Api Post '/policy/customer/acknowledge' @{version=$testVersion} $customer
    if(!$ackEn.data.accepted -or $ackEn.data.acceptedVersion -ne $testVersion){throw 'Acknowledgement of the translated version lost its server version.'}

    Write-Output 'PASS: public terms with rules from system settings, first-login and requires-acceptance flags on login/me, Customer-only view, acknowledge by version (wrong version rejected, replay idempotent, audit IP), synced across sessions, Admin publishes a new version (validation, duplicate, English text required, 403 for Customer) and the Customer is asked again; translations.vi/en belong to the served version (baseline served with its approved English text, en = null without one) and acceptance keeps the server version.'
}
finally {
    foreach($session in $sessions.Values){try{Call-Api Post '/auth/logout' @{refreshToken=$session.refreshToken} $session.accessToken|Out-Null}catch{Write-Warning 'Smoke session logout failed.'}}
    if($testVersion){ Sql "DELETE FROM washgo.terms_policies WHERE version='$testVersion';" | Out-Null }
    Sql "UPDATE washgo.users SET is_active=false WHERE id='$customerB';" | Out-Null
}
