param([string]$BaseUrl='http://127.0.0.1:5088',[string]$PostgresContainer,[string]$PostgresUser='postgres',[string]$Database='washgo_ci')
if ($Database -ne 'washgo_ci' -or -not ([Uri]$BaseUrl).IsLoopback) { throw 'This suite requires the disposable CI database and Mock payments.' }
. "$PSScriptRoot/order-security.ps1" -BaseUrl $BaseUrl -PostgresContainer $PostgresContainer -PostgresUser $PostgresUser -Database $Database -HelpersOnly
. "$PSScriptRoot/shipper-fixtures.ps1"
$sessions=@{}; $run=[Guid]::NewGuid().ToString('N').Substring(0,12)

function Check($Condition,$Message) { if(!$Condition){throw $Message} }
function New-CommissionOrder([int]$Amount) {
    $slot=(Call-Api Get "/customer/lockers/$lockerId" $null $customer).data.availableSlots[0]
    $order=(Call-Api Post '/wash-order/' @{lockerId=$lockerId;boxId=$slot.id;paymentMethod=2;
        items=@(@{serviceId=$service.id;quantity=1;weightKg=1})} $customer).data
    Sql "UPDATE washgo.orders SET status=8,merchant_id='$merchantId',total_amount=$Amount,discount_amount=0,final_amount=$Amount,actual_weight_kg=1,commission_rate_applied=20 WHERE id='$($order.id)';" | Out-Null
    $order.id
}
function Add-ShopFee($Id,[int]$Amount) {
    $cycle=[Guid]::NewGuid()
    Sql @"
BEGIN;
INSERT INTO washgo.order_storage_cycles(id,order_id,merchant_id,state,basis,shop_address,created_at,intake_at,locker_fee,warehouse_fee)
VALUES('$cycle','$Id','$merchantId',3,'CommissionFixture','Test shop',now()-interval '1 hour',now()-interval '1 hour',0,0);
UPDATE washgo.orders SET status=13, active_storage_cycle_id='$cycle', storage_workflow_version=1, moved_to_storage_at=now()-interval '1 hour',
    operational_settings_json=COALESCE(operational_settings_json, '{}'::jsonb) || jsonb_build_object('StorageFeePerDay',$Amount)
WHERE id='$Id';
COMMIT;
"@ | Out-Null
}
function Pay-Commission($Id,$Path,[decimal]$Amount,$Quote=$null) {
    $body=@{orderId=$Id;paymentMethod=2}
    if($Quote){$body.expectedQuoteToken=$Quote}
    $pay=(Call-Api Post $Path $body $customer).data
    Check ($pay.paymentUrl -match '/payment/mock-checkout' -and $pay.amount -eq $Amount) "Unexpected payment quote for $Id at $Path."
    $receipt=@{orderId=$Id;transactionReference=$pay.transactionReference;success=$true}
    foreach($attempt in 1..2){ Call-Api Post '/payment/callback' $receipt $admin | Out-Null }
}
function Read-Overview($Id,$Token=$admin) { (Call-Api Get "/wash-order/$Id/payment-overview" $null $Token).data }
function Settlement-Quote($From,$To) {
    (Call-Api Post '/finance/settlements/quote' @{merchantId=$merchantId;fromDate=$From;toDate=$To} $admin).data
}

try {
    $sessions.Admin=(Call-Api Post '/auth/login' @{email='admin@washgo.vn';password='Admin@123'} $null).data
    $sessions.Customer=(Call-Api Post '/auth/login' @{email='customer@washgo.vn';password='Customer@123'} $null).data
    $sessions.Shop=New-FixtureMerchant "$run-a"
    $sessions.Other=New-FixtureMerchant "$run-b"
    $admin=$sessions.Admin.accessToken; $customer=$sessions.Customer.accessToken
    $merchant=$sessions.Shop.accessToken; $merchantId=$sessions.Shop.user.id
    $other=$sessions.Other.accessToken; $otherId=$sessions.Other.user.id
    $service=(Call-Api Post '/customer/services/filter' @{page=1;take=100} $customer).list |
        Where-Object { $_.unit -eq 'kg' } | Select-Object -First 1
    $lockerId=(Call-Api Post '/locker/' @{merchantIds=@($merchantId);name="Storage commission $run";address='Fixture';district='Test';
        city='Test';latitude=10.77;longitude=106.69;boxCount=3} $admin).data.id
    $from=[DateTimeOffset]::UtcNow.AddMinutes(-1).ToUnixTimeSeconds()

    $combined=New-CommissionOrder 45000
    Add-ShopFee $combined 500000
    $summary=(Call-Api Get "/payment/orders/$combined/summary" $null $customer).data
    Pay-Commission $combined "/payment/orders/$combined/checkout" 545000 $summary.quote.quoteToken
    $all=(Read-Overview $combined).merchantFinance
    Check ($all.commissionSnapshot.base -eq 545000 -and $all.commissionSnapshot.commission -eq 109000 -and
        $all.commission -eq 109000 -and $all.payout -eq 436000 -and $all.storageShare.merchantCollected -eq 400000) '545k combined split is incorrect.'

    $later=New-CommissionOrder 56000
    Pay-Commission $later '/payment/create-url' 56000
    Start-Sleep -Seconds 2
    $cutoff=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()-1
    $quote=Settlement-Quote $from $cutoff
    Check ($quote.canCreate -and $quote.summary.payoutAmount -eq 480800 -and $quote.summary.storageFeeIncome -eq 400000) 'First settlement did not match collected service and storage.'
    $saved=(Call-Api Post '/finance/settlements' @{merchantId=$merchantId;fromDate=$from;toDate=$cutoff;quoteToken=$quote.quoteToken;
        operationId=[Guid]::NewGuid()} $admin).data
    Call-Api Post "/finance/settlements/$($saved.id)/confirm-paid" @{reference="CI-$run";expectedVersion=$saved.version;
        operationId=[Guid]::NewGuid()} $admin | Out-Null

    Add-ShopFee $later 20000
    $unpaid=Read-Overview $later
    Check ($unpaid.totals.grossOutstanding -eq 20000 -and $unpaid.totals.cashPaid -eq 56000 -and
        $unpaid.merchantFinance.payout -eq 44800 -and $unpaid.merchantFinance.storageShare.merchantQuoted -eq 16000 -and
        $unpaid.merchantFinance.storageShare.merchantCollected -eq 0) 'Unpaid storage was counted or laundry was charged again.'
    Sql "UPDATE washgo.orders SET merchant_id='$otherId', commission_rate_applied=55 WHERE id='$later';" | Out-Null
    Pay-Commission $later '/payment/overdue-fee/create-url' 20000
    $nextCutoff=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+1
    $paid=Read-Overview $later
    Check ($paid.totals.cashPaid -eq 76000 -and $paid.totals.grossOutstanding -eq 0 -and $paid.merchantFinance.commissionSnapshot.base -eq 56000 -and
        $paid.merchantFinance.commission -eq 15200 -and $paid.merchantFinance.payout -eq 60800 -and
        $paid.merchantFinance.storageShare.platformCommissionCollected -eq 4000) 'Later 20k charge was duplicated, repriced or attributed to the wrong Merchant.'
    $historical=Read-Overview $later $merchant
    Check ($historical.totals.dataStatus -eq 'MerchantLedgerOnly' -and $historical.merchantFinance.payout -eq 60800 -and
        @($historical.obligations).Count -eq 0 -and (Read-Overview $later $other).merchantFinance.payout -eq 0) 'Reassignment changed ownership of recorded income.'
    $report=(Call-Api Get '/merchant-reports/lifetime' $null $merchant).data
    Check ($report.storageFeeIncome -eq 416000 -and $report.merchantPayout -eq 496800) 'Merchant report diverges from the ledger.'
    $csv=Invoke-WebRequest -UseBasicParsing -Uri "$BaseUrl/merchant-reports/export?period=today" -Headers @{Authorization="Bearer $merchant"}
    $csvText=if($csv.Content -is [byte[]]){[Text.Encoding]::UTF8.GetString($csv.Content)}else{$csv.Content}
    Check ($csvText -match '416000') 'Merchant CSV omitted storage fee income.'

    $frozen=(Call-Api Get "/finance/settlements/$($saved.id)/orders" $null $admin).data
    $firstLine=$frozen.lines | Where-Object { $_.orderId -eq $later }
    # Include the late receipt's fractional second, then wait for that period to end.
    $remainingMs=[Math]::Ceiling(([DateTimeOffset]::FromUnixTimeSeconds($nextCutoff)-[DateTimeOffset]::UtcNow).TotalMilliseconds)
    if($remainingMs -gt 0){Start-Sleep -Milliseconds $remainingMs}
    $next=Settlement-Quote ($cutoff+1) $nextCutoff
    Check ($frozen.isSnapshot -and $firstLine.payout -eq 44800 -and $firstLine.storageFeeIncome -eq 0 -and
        $next.summary.payoutAmount -eq 16000 -and $next.summary.storageFeeIncome -eq 16000) 'Later storage changed an already-paid period or was not carried into the next one.'
    Write-Output 'PASS: 545k combined split, 56k + 20k later split, exact ledger and CSV, callback replay, Merchant reassignment and frozen paid settlement.'
}
finally {
    foreach($session in $sessions.Values){
        try{Call-Api Post '/auth/logout' @{refreshToken=$session.refreshToken} $session.accessToken | Out-Null}catch{}
    }
}
