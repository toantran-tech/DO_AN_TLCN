param(
    [string]$BaseUrl='http://localhost:5000',
    [string]$PostgresContainer='washgo_postgres',
    [string]$PostgresUser='postgres',
    [string]$Database='washgo_db'
)
. "$PSScriptRoot/order-security.ps1" -BaseUrl $BaseUrl -PostgresContainer $PostgresContainer -PostgresUser $PostgresUser -Database $Database -HelpersOnly

# LOCAL DEV ONLY: Admin reconfigures the boxes of a fixture locker (cloned from an active locker, removed in finally).
# Fixture: boxes 1-4 Standard (box 4 holds goods), 5-6 Small. Existing lockers, orders and prices are never changed.
$run=[Guid]::NewGuid().ToString('N').Substring(0,8)
$lockerId=[Guid]::NewGuid()
$session=$null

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
function Op(){ [Guid]::NewGuid().ToString() }
function Detail(){ (Expect (Raw Get "/locker/$lockerId" $null $admin) 200 $null 'Locker detail').Json.data }
function Slots(){ (Sql "SELECT string_agg(slot_number || ':' || size, ',' ORDER BY slot_number) FROM washgo.locker_slots WHERE locker_id='$lockerId' AND NOT is_deleted;").Trim() }
function Body($d,$Layout,$LayoutVersion,$Key){
    $b=@{id="$lockerId";operationId=$Key;expectedVersion=$d.version;name=$d.name;address=$d.address;city=$d.city;latitude=$d.latitude;longitude=$d.longitude;
         lockerType=$d.lockerType;description=$d.description;status=$d.status;serviceAreaId=$d.serviceAreaId}
    if($null -ne $Layout){ $b.boxLayout=@($Layout); $b.expectedBoxLayoutVersion=$LayoutVersion }
    $b
}

try {
    $session=(Call-Api Post '/auth/login' @{email='admin@washgo.vn';password='Admin@123'} $null).data
    $admin=$session.accessToken
    $template=(Sql "SELECT l.id FROM washgo.lockers l WHERE NOT l.is_deleted AND l.status=1 AND EXISTS (SELECT 1 FROM washgo.locker_slots s WHERE s.locker_id=l.id AND NOT s.is_deleted) AND EXISTS (SELECT 1 FROM washgo.locker_merchants lm WHERE lm.locker_id=l.id) LIMIT 1;").Trim()
    Check $template 'An active locker with a Merchant is required.'
    $slots=(1..6 | ForEach-Object {
        $size=if($_ -le 4){2}else{1}; $status=if($_ -eq 4){2}else{1}
        "INSERT INTO washgo.locker_slots SELECT (jsonb_populate_record(NULL::washgo.locker_slots, to_jsonb(s) || jsonb_build_object('id',gen_random_uuid(),'locker_id','$lockerId','slot_number',$_,'size',$size,'status',$status,'is_deleted',false))).* FROM washgo.locker_slots s WHERE locker_id='$template' AND NOT is_deleted LIMIT 1;"
    }) -join "`n"
    Sql @"
BEGIN;
INSERT INTO washgo.lockers
SELECT (jsonb_populate_record(NULL::washgo.lockers, to_jsonb(l) || jsonb_build_object(
 'id','$lockerId','code','BL_$run','name','Box layout fixture $run','images',NULL,
 'total_slots',6,'available_slots',5,'is_deleted',false,'status',1))).*
FROM washgo.lockers l WHERE id='$template';
$slots
INSERT INTO washgo.locker_merchants
SELECT (jsonb_populate_record(NULL::washgo.locker_merchants, to_jsonb(lm) || jsonb_build_object('id',gen_random_uuid(),'locker_id','$lockerId'))).*
FROM washgo.locker_merchants lm WHERE locker_id='$template';
COMMIT;
"@ | Out-Null

    Write-Output '1. Detail reports the box layout version and which boxes can be reconfigured'
    $d=Detail
    Check ($d.boxLayoutVersion -and $d.canEditBoxLayout -eq $true) 'Detail misses boxLayoutVersion/canEditBoxLayout.'
    $box4=$d.boxes | Where-Object boxNumber -eq '4'
    Check ($box4.canEdit -eq $false -and $box4.editBlockedReason) 'Occupied box 4 is reported as editable.'
    Check (@($d.boxes | Where-Object { $_.boxNumber -ne '4' -and !$_.canEdit }).Count -eq 0) 'A free box is reported as not editable.'

    Write-Output '2. Plan from group counts: removes free boxes with the highest numbers, adds new numbers after the highest ever used'
    $plan=(Expect (Raw Post "/locker/$lockerId/box-layout/plan" @{groups=@(@{size=1;count=1},@{size=2;count=3},@{size=3;count=2})} $admin) 200 $null 'Plan 1 Small + 3 Standard + 2 Large').Json.data
    Check (((@($plan.removed | ForEach-Object boxNumber) | Sort-Object) -join ',') -eq '3,6') "Plan removes $(@($plan.removed | ForEach-Object boxNumber) -join ',') instead of 3,6."
    Check (((@($plan.added | ForEach-Object boxNumber)) -join ',') -eq '7,8' -and @($plan.added | Where-Object size -ne 3).Count -eq 0) 'Plan adds the wrong numbers/sizes.'
    Check ($plan.totalBoxes -eq 6 -and $plan.keptCount -eq 4 -and $plan.boxLayoutVersion -eq $d.boxLayoutVersion) 'Plan totals/version are wrong.'
    $blocked=Expect (Raw Post "/locker/$lockerId/box-layout/plan" @{groups=@(@{size=1;count=2},@{size=3;count=4})} $admin) 409 'BoxLayoutBlocked' 'Plan that must remove the occupied box'
    Check (@($blocked.Json.meta.boxes | Where-Object boxNumber -eq '4').Count -eq 1) 'Blocked plan does not name box 4.'
    Expect (Raw Post "/locker/$lockerId/box-layout/plan" @{groups=@(@{size=2;count=150},@{size=3;count=51})} $admin) 400 'ValidationFailed' 'Plan over 200 boxes' | Out-Null
    Expect (Raw Post "/locker/$lockerId/box-layout/plan" @{groups=@(@{size=9;count=1})} $admin) 400 'ValidationFailed' 'Plan with an unknown size' | Out-Null

    Write-Output '3. Field errors and blocked boxes never apply a partial layout'
    $keep=@($d.boxes | ForEach-Object { @{id=$_.id;size=$_.size} })
    $err=Expect (Raw Put '/locker' (Body $d (@($keep) + @(@{boxNumber='3';size=2})) $d.boxLayoutVersion (Op)) $admin) 400 'ValidationFailed' 'Reuse of an existing number'
    Check ($err.Json.errors.PSObject.Properties.Name -contains 'boxLayout[6].boxNumber') 'Field error not keyed by item.'
    $renumber=@($d.boxes | ForEach-Object { @{id=$_.id;size=$_.size;boxNumber=$(if($_.boxNumber -eq '1'){'9'}else{$_.boxNumber})} })
    Expect (Raw Put '/locker' (Body $d $renumber $d.boxLayoutVersion (Op)) $admin) 400 'ValidationFailed' 'Renumbering an existing box' | Out-Null
    Expect (Raw Put '/locker' (Body $d @() $d.boxLayoutVersion (Op)) $admin) 400 'ValidationFailed' 'Empty layout' | Out-Null
    Expect (Raw Put '/locker' (Body $d (@($keep) + @(1..195 | ForEach-Object { @{size=2} })) $d.boxLayoutVersion (Op)) $admin) 400 'ValidationFailed' 'Layout over 200 boxes' | Out-Null
    $resize=@($d.boxes | ForEach-Object { @{id=$_.id;size=$(if($_.boxNumber -eq '4'){3}else{$_.size})} })
    $r=Expect (Raw Put '/locker' (Body $d $resize $d.boxLayoutVersion (Op)) $admin) 409 'BoxLayoutBlocked' 'Resizing the occupied box'
    Check ($r.Json.meta.boxes[0].action -eq 'Resize') 'Blocked resize does not say Resize.'
    Expect (Raw Put '/locker' (Body $d $keep $null (Op)) $admin) 400 'ExpectedBoxLayoutVersionRequired' 'Missing expectedBoxLayoutVersion' | Out-Null
    Check ((Slots) -eq '1:2,2:2,3:2,4:2,5:1,6:1') 'A rejected request changed the boxes.'

    Write-Output '4. Applying the plan keeps ids/numbers, soft-deletes removed boxes, adds new ones and updates the counters in one save'
    $key=Op
    $saved=(Expect (Raw Put '/locker' (Body $d $plan.boxLayout $plan.boxLayoutVersion $key) $admin) 200 $null 'Apply plan').Json.data
    Check ((Slots) -eq '1:2,2:2,4:2,5:1,7:3,8:3') "Saved layout is $(Slots)."
    Check (((Sql "SELECT count(*) FROM washgo.locker_slots WHERE locker_id='$lockerId' AND is_deleted AND slot_number IN (3,6);").Trim()) -eq '2') 'Removed boxes were not soft-deleted.'
    Check (((Sql "SELECT total_slots || '/' || available_slots FROM washgo.lockers WHERE id='$lockerId';").Trim()) -eq '6/5') 'Counters were not updated.'
    Check ($saved.boxLayoutVersion -and $saved.boxLayoutVersion -ne $d.boxLayoutVersion -and @($saved.boxes).Count -eq 6) 'Response misses the new boxes/version.'
    Check ((@($saved.boxes | Where-Object boxNumber -eq '1')[0].id) -eq (@($d.boxes | Where-Object boxNumber -eq '1')[0].id)) 'A kept box changed its id.'
    $again=Expect (Raw Put '/locker' (Body $d $plan.boxLayout $plan.boxLayoutVersion $key) $admin) 200 $null 'Replay same operationId'
    Check ((Slots) -eq '1:2,2:2,4:2,5:1,7:3,8:3') 'Replay applied the layout twice.'
    Expect (Raw Put '/locker' (Body (Detail) $keep $d.boxLayoutVersion (Op)) $admin) 409 'BoxLayoutChanged' 'Stale boxLayoutVersion' | Out-Null
    Check (((Sql "SELECT count(*) FROM washgo.audit_logs WHERE resource_id='$lockerId' AND action='BoxLayout';").Trim()) -eq '1') 'BoxLayout audit missing or duplicated.'

    Write-Output '5. Omitting boxLayout keeps the boxes; numbers are never reused'
    $d2=Detail
    $named=Body $d2 $null $null (Op); $named.name="Box layout fixture $run renamed"
    Expect (Raw Put '/locker' $named $admin) 200 $null 'Edit details without boxLayout' | Out-Null
    Check ((Slots) -eq '1:2,2:2,4:2,5:1,7:3,8:3') 'Editing details changed the boxes.'
    $d3=Detail
    $plan2=(Expect (Raw Post "/locker/$lockerId/box-layout/plan" @{groups=@(@{size=1;count=1},@{size=2;count=3},@{size=3;count=3})} $admin) 200 $null 'Plan one more Large').Json.data
    Check (((@($plan2.added | ForEach-Object boxNumber)) -join ',') -eq '9') 'New box reused a removed number.'

    Write-Output 'PASS: Admin box layout - detail capability per box, group plan (free highest-numbered boxes removed, new numbers after the highest ever used, blocked boxes named), field errors per item, 409 for occupied boxes and stale layout version, atomic apply with soft delete, kept ids/numbers, counters, audit and replay; omitted boxLayout keeps the boxes.'
}
finally {
    if($session){ try { Call-Api Post '/auth/logout' @{refreshToken=$session.refreshToken} $session.accessToken | Out-Null } catch { } }
    try { Sql @"
BEGIN;
DELETE FROM washgo.locker_merchants WHERE locker_id='$lockerId';
DELETE FROM washgo.locker_slots WHERE locker_id='$lockerId';
DELETE FROM washgo.lockers WHERE id='$lockerId';
COMMIT;
"@ | Out-Null } catch { Write-Warning "Box layout smoke cleanup failed: $($_.Exception.Message)" }
}
