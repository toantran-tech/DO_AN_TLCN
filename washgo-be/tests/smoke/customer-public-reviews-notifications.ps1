param([string]$BaseUrl='http://localhost:5000',[string]$PostgresContainer='washgo_postgres',[string]$PostgresUser='postgres',[string]$Database='washgo_db')
. "$PSScriptRoot/order-security.ps1" -BaseUrl $BaseUrl -PostgresContainer $PostgresContainer -PostgresUser $PostgresUser -Database $Database -HelpersOnly
trap { Write-Warning $_.Exception.Message; Write-Warning $_.ScriptStackTrace; break }
# Disposable dev/CI records; no production payment or external SMTP.
$sessions=@{};$orderIds=@();$lockerId=$null;$run=[Guid]::NewGuid().ToString('N');$notes=@(1..4|ForEach-Object{[Guid]::NewGuid()})
function Review($Id) { (Call-Api Get "/rating/$Id" $null $admin).data }
function Publish($Id,$Public) {
    $body=@{expectedVersion=(Review $Id).version;operationId=[Guid]::NewGuid().ToString();publishForCustomers=$Public}
    $first=(Call-Api Post "/rating/$Id/publish" $body $admin).data
    $again=(Call-Api Post "/rating/$Id/publish" $body $admin).data
    if($first.version -ne $again.version){throw 'Publish replay changed version.'}
}
function Visibility($Id,$Hidden) {
    Call-Api Patch "/rating/$Id/visibility" @{expectedVersion=(Review $Id).version;operationId=[Guid]::NewGuid().ToString();isHidden=$Hidden;reason='Fixture moderation'} $admin | Out-Null
}
function Upload-ReviewVideo($Name,$Mime,[byte[]]$Bytes) {
    Add-Type -AssemblyName System.Net.Http
    $client=New-Object System.Net.Http.HttpClient
    try {
        $client.DefaultRequestHeaders.Authorization=New-Object System.Net.Http.Headers.AuthenticationHeaderValue('Bearer',$customer)
        $form=New-Object System.Net.Http.MultipartFormDataContent
        $content=New-Object System.Net.Http.ByteArrayContent(,$Bytes)
        $content.Headers.ContentType=[System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($Mime)
        $form.Add($content,'file',$Name)
        $response=$client.PostAsync("$BaseUrl/files/videos",$form).Result
        if([int]$response.StatusCode -ne 201){throw "Review video upload failed with HTTP $([int]$response.StatusCode)."}
        ($response.Content.ReadAsStringAsync().Result | ConvertFrom-Json).data.url
    } finally { $client.Dispose() }
}
try {
    foreach($role in @('Admin','Customer','Merchant')) {
        for($attempt=0;$attempt -lt 2;$attempt++) {
            try{$sessions[$role]=(Call-Api Post '/auth/login' @{email="$($role.ToLower())@washgo.vn";password="${role}@123"} $null).data;break}
            catch{if($attempt -gt 0 -or [int]$_.Exception.Response.StatusCode -ne 429){throw};Start-Sleep -Seconds 60}
        }
    }
    $admin=$sessions.Admin.accessToken;$customer=$sessions.Customer.accessToken;$owner=$sessions.Customer.user.id
    $baseline=(Call-Api Get '/customer/reviews/summary' $null $customer).data
    $guestBaseline=(Call-Api Get '/customer/reviews/summary' $null $null).data
    $locker=(Call-Api Post '/locker/' @{merchantId=$sessions.Merchant.user.id;code="PUB_$run";name='Public review fixture';address='Fixture';district='Test';city='Test';latitude=10.77;longitude=106.69;boxes=@(@{boxNumber='1';size=2})} $admin).data
    $lockerId=[Guid]$locker.id
    $slot=(Call-Api Get "/customer/lockers/$lockerId" $null $customer).data.availableSlots[0]
    $service=(Call-Api Post '/customer/services/filter' @{page=1;take=1} $customer).list[0]
    $item=@{serviceId=$service.id;quantity=1}
    if($service.unit -eq 'kg'){$item.weightKg=1}
    $created=(Call-Api Post '/wash-order/' @{lockerId="$lockerId";boxId=$slot.id;items=@($item);paymentMethod=2} $customer).data
    $orderIds+=([Guid]$created.id);$ratingIds=@(1..3|ForEach-Object{[Guid]::NewGuid()})
    foreach($n in 0..2) {
        $orderId=if($n -eq 0){$orderIds[0]}else{[Guid]::NewGuid()}
        if($n -gt 0){
            $orderIds+=$orderId
            Sql "INSERT INTO washgo.orders SELECT (jsonb_populate_record(NULL::washgo.orders,to_jsonb(o)||jsonb_build_object('id','$orderId','order_code','PU$($run.Substring(0,14))$n','merchant_order_code',NULL,'receipt_number',NULL))).* FROM washgo.orders o WHERE id='$($created.id)';" | Out-Null
        }
        $stars=5-$n
        Sql @"
UPDATE washgo.orders SET status=12 WHERE id='$orderId';
INSERT INTO washgo.order_ratings (id,order_id,order_code,customer_id,customer_name,overall_stars,comment,image_urls,video_urls,is_hidden,is_deleted,created_on,modified_on)
VALUES ('$($ratingIds[$n])','$orderId','PU$($run.Substring(0,14))$n','$owner','Private fixture name',$stars,'Approved testimonial $run $n',ARRAY[]::text[],ARRAY[]::text[],false,false,extract(epoch from now())::bigint,extract(epoch from now())::bigint);
"@ | Out-Null
    }
    $boundary='WashGo'+[Guid]::NewGuid().ToString('N')
    $image=[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jG1kAAAAASUVORK5CYII=')
    $prefix=[Text.Encoding]::UTF8.GetBytes("--$boundary`r`nContent-Disposition: form-data; name=`"file`"; filename=`"fixture.png`"`r`nContent-Type: image/png`r`n`r`n")
    $suffix=[Text.Encoding]::UTF8.GetBytes("`r`n--$boundary--`r`n")
    $uploaded=(Invoke-RestMethod -Uri "$BaseUrl/files/images" -Method Post -Headers @{Authorization="Bearer $customer"} -ContentType "multipart/form-data; boundary=$boundary" -Body ([byte[]]($prefix+$image+$suffix))).data.url
    if(!$uploaded){throw 'Image upload fixture missing.'}
    $mp4=Upload-ReviewVideo 'fixture.mp4' 'video/mp4' ([byte[]]@(0,0,0,12,102,116,121,112,105,115,111,109))
    $webm=Upload-ReviewVideo 'fixture.webm' 'video/webm' ([byte[]]@(26,69,223,163,0,0,0,0,0,0,0,0))
    $mov=Upload-ReviewVideo 'fixture.mov' 'video/quicktime' ([byte[]]@(0,0,0,12,102,116,121,112,113,116,32,32))
    Sql "UPDATE washgo.order_ratings SET image_urls=ARRAY['$uploaded'],video_urls=ARRAY['$mp4','$webm'] WHERE id='$($ratingIds[0])';" | Out-Null
    Publish $ratingIds[0] $false
    if((Call-Api Get '/customer/reviews/summary' $null $customer).data.total -ne $baseline.total){throw 'Merchant-only approval leaked to Customer.'}
    Publish $ratingIds[0] $true
    Publish $ratingIds[1] $true
    $page=(Call-Api Get '/customer/reviews?page=1&take=1' $null $customer).data
    if($page.total -ne ($baseline.total+2) -or @($page.items).Count -ne 1 -or !$page.hasMore){throw 'Public paging/count mismatch.'}
    $all=(Call-Api Get '/customer/reviews?page=1&take=20' $null $customer).data.items
    $mine=@($all|Where-Object{$_.comment -like "*$run*"})
    if($mine.Count -ne 2){throw 'Unapproved review released or approved review missing.'}
    foreach($item in $mine){
        if($item.id -in $ratingIds -or $item.id -in $orderIds){throw 'Public ID reuses an internal identity.'}
        if(@($item.PSObject.Properties.Name|Where-Object{$_ -notin @('id','overallStars','comment','imageUrls','videoUrls','publishedAt')}).Count){throw 'Public feedback leaked internal fields.'}
    }
    $five=(Call-Api Get '/customer/reviews?page=1&take=20&stars=5' $null $customer).data
    if(@($five.items|Where-Object{$_.overallStars -ne 5}).Count -or !@($five.items|Where-Object{$_.comment -like "*$run*"}).Count){throw 'Valid stars filter ignored.'}
    $summary=(Call-Api Get '/customer/reviews/summary' $null $customer).data
    if($summary.total -ne ($baseline.total+2) -or @($summary.distribution).Count -ne 5){throw 'Summary not based on the whole released set.'}
    if($baseline.total -eq 0 -and $summary.averageStars -ne 4.5){throw 'Average calculation wrong.'}
    $withImage=@($mine|Where-Object{$_.overallStars -eq 5})[0]
    if(@($withImage.imageUrls).Count -ne 1 -or $withImage.imageUrls[0] -match ($owner -replace '-','') -or $withImage.imageUrls[0] -like '/uploads/*'){throw 'Public media exposes owner/path.'}
    $publicImage=$withImage.imageUrls[0]
    $publicVideo="/customer/reviews/$($withImage.id)/videos"
    if(($withImage.videoUrls -join ',') -ne "$publicVideo/0,$publicVideo/1"){throw 'Public video aliases are missing, unordered, or disclose storage paths.'}
    $video=Invoke-WebRequest -Uri "$BaseUrl$publicVideo/0" -UseBasicParsing
    if($video.StatusCode -ne 200 -or $video.Headers['Content-Type'] -ne 'video/mp4' -or $video.RawContentLength -ne 12 -or
       $video.Headers['Cache-Control'] -ne 'no-store' -or $video.Headers['X-Content-Type-Options'] -ne 'nosniff'){throw 'Guest MP4 response has incorrect media headers or bytes.'}
    $otherVideo=Invoke-WebRequest -Uri "$BaseUrl$publicVideo/1" -Headers @{Authorization="Bearer $customer"} -UseBasicParsing
    if($otherVideo.Headers['Content-Type'] -ne 'video/webm' -or $otherVideo.RawContentLength -ne 12){throw 'Customer WebM response has incorrect MIME or bytes.'}
    foreach($index in @(-1,2,99)){Assert-Status 404 Get "$publicVideo/$index" $null $null}
    Assert-Status 404 Get "/customer/reviews/$($ratingIds[0])/videos/0" $null $null
    $media=Invoke-WebRequest -Uri "$BaseUrl$publicImage" -Headers @{Authorization="Bearer $customer"} -UseBasicParsing
    if($media.StatusCode -ne 200 -or $media.Headers['Cache-Control'] -ne 'no-store'){throw 'Anonymous media response missing/no-store absent.'}
    Visibility $ratingIds[0] $true
    if((Call-Api Get '/customer/reviews/summary' $null $customer).data.total -ne ($baseline.total+1)){throw 'Hide did not update summary.'}
    Assert-Status 404 Get $publicImage $null $customer
    Assert-Status 404 Get "$publicVideo/0" $null $null
    Visibility $ratingIds[0] $false
    if((Call-Api Get '/customer/reviews/summary' $null $customer).data.total -ne ($baseline.total+2)){throw 'Show did not restore publication.'}
    foreach($path in @('/customer/reviews?stars=6','/customer/reviews?take=21','/customer/reviews?page=0','/customer/reviews?serviceId=invalid')){Assert-Status 400 Get $path $null $customer}
    # One publication reaches Customers and anonymous visitors alike (Duyệt và công khai).
    $guest=(Call-Api Get '/customer/reviews?page=1&take=20' $null $null).data
    if (@($guest.items|Where-Object{$_.comment -like "*$run*"}).Count -ne 2) { throw 'Published reviews must reach anonymous visitors too.' }
    if ((Review $ratingIds[0]).guestApprovedAt -eq $null) { throw 'Publishing did not set the guest milestone.' }
    $guestPublish=@{publishForGuests=$true;expectedVersion=(Review $ratingIds[0]).version;operationId=[Guid]::NewGuid().ToString()}
    $approved=(Call-Api Post "/rating/$($ratingIds[0])/publish" $guestPublish $admin).data
    $replayed=(Call-Api Post "/rating/$($ratingIds[0])/publish" $guestPublish $admin).data
    if (!$approved.guestApprovedAt -or $approved.version -ne $replayed.version -or $approved.publicApprovedAt -ne $replayed.publicApprovedAt) { throw 'Guest approval/replay invalid.' }
    $guest=(Call-Api Get '/customer/reviews?page=1&take=20' $null $null).data
    $guestMine=@($guest.items|Where-Object{$_.comment -like "*$run*"})
    if ($guestMine.Count -ne 2 -or @($guestMine | ForEach-Object id) -notcontains $withImage.id) { throw 'Guest feed misses published reviews or shows unapproved ones.' }
    if (@($guestMine[0].PSObject.Properties.Name|Where-Object{$_ -notin @('id','overallStars','comment','imageUrls','videoUrls','publishedAt')}).Count) { throw 'Guest review leaked private fields.' }
    $withoutVideo=@($guestMine | Where-Object overallStars -eq 4)[0]
    $legacyAlias="/customer/reviews/$($withoutVideo.id)/videos/0"
    $oldVersion=(Review $ratingIds[1]).version
    Sql "UPDATE washgo.order_ratings SET video_urls=ARRAY['$mov'] WHERE id='$($ratingIds[1])';" | Out-Null
    $fresh=Review $ratingIds[1]
    if(!$fresh.canRefreshPublicVideos){throw 'Published review with an unapproved video cannot be approved again.'}
    $beforeVideoApproval=(Call-Api Get '/customer/reviews?page=1&take=20&stars=4' $null $null).data.items |
        Where-Object id -eq $withoutVideo.id
    if($null -eq $beforeVideoApproval.videoUrls -or $beforeVideoApproval.videoUrls.Count -ne 0){throw 'Unapproved video leaked through the list.'}
    Assert-Status 404 Get $legacyAlias $null $null
    Assert-Status 409 Post "/rating/$($ratingIds[1])/publish" @{expectedVersion=$oldVersion;publishForGuests=$true} $admin
    Publish $ratingIds[1] $true
    $refresh=Review $ratingIds[1]
    if($refresh.canRefreshPublicVideos -or $refresh.publicApprovedAt -ne $fresh.publicApprovedAt){throw 'Video approval changed the original publication date or stayed pending.'}
    $movResult=Invoke-WebRequest -Uri "$BaseUrl$legacyAlias" -UseBasicParsing
    if($movResult.Headers['Content-Type'] -ne 'video/quicktime' -or $movResult.RawContentLength -ne 12){throw 'MOV was not served after explicit video approval.'}
    Sql "UPDATE washgo.order_ratings SET video_urls=ARRAY['$webm','$mov'] WHERE id='$($ratingIds[0])';" | Out-Null
    $changed=(Call-Api Get '/customer/reviews?page=1&take=20&stars=5' $null $null).data.items | Where-Object id -eq $withImage.id
    if(($changed.videoUrls -join ',') -ne "$publicVideo/1"){throw 'Removing a video exposed its replacement before re-approval.'}
    Assert-Status 404 Get "$publicVideo/0" $null $null
    $missing="/uploads/$($owner -replace '-', '')/$([Guid]::NewGuid().ToString('N')).mp4"
    Sql "UPDATE washgo.order_ratings SET video_urls=ARRAY['$missing','$webm'],public_video_urls=ARRAY['$missing','$webm'] WHERE id='$($ratingIds[0])';" | Out-Null
    $filtered=(Call-Api Get '/customer/reviews?page=1&take=20&stars=5' $null $null).data.items | Where-Object id -eq $withImage.id
    if(($filtered.videoUrls -join ',') -ne "$publicVideo/1"){throw 'Missing media changed the remaining video index or hid the review.'}
    Assert-Status 404 Get "$publicVideo/0" $null $null
    $wrongOwner="/uploads/$($sessions.Admin.user.id -replace '-', '')/$([Guid]::NewGuid().ToString('N')).mp4"
    Sql "UPDATE washgo.order_ratings SET video_urls=ARRAY['$wrongOwner','$webm'],public_video_urls=ARRAY['$wrongOwner','$webm'] WHERE id='$($ratingIds[0])';" | Out-Null
    Assert-Status 404 Get "$publicVideo/0" $null $null
    Sql "UPDATE washgo.order_ratings SET video_urls=ARRAY['$mp4','$webm'],public_video_urls=ARRAY['$mp4','$webm'] WHERE id='$($ratingIds[0])';" | Out-Null
    $guestSummary=(Call-Api Get '/customer/reviews/summary' $null $null).data
    if ($guestSummary.total -ne ($guestBaseline.total+2) -or @($guestSummary.distribution).Count -ne 5) { throw 'Guest summary has wrong approval scope.' }
    $guestImage=Invoke-WebRequest -Uri "$BaseUrl$publicImage" -UseBasicParsing
    if ($guestImage.StatusCode -ne 200 -or $guestImage.Headers['Cache-Control'] -ne 'no-store') { throw 'Guest image must load without JWT and without caching.' }
    Sql "UPDATE washgo.orders SET is_deleted=true WHERE id='$($orderIds[0])';" | Out-Null
    Assert-Status 404 Get $publicImage $null $null
    Assert-Status 404 Get "$publicVideo/0" $null $null
    if ((Call-Api Get '/customer/reviews/summary' $null $null).data.total -ne ($guestBaseline.total+1)) { throw 'Review of deleted order remained public.' }
    Sql "UPDATE washgo.orders SET is_deleted=false WHERE id='$($orderIds[0])';" | Out-Null
    Sql "UPDATE washgo.order_ratings SET is_deleted=true WHERE id='$($ratingIds[0])';" | Out-Null
    Assert-Status 404 Get $publicImage $null $null
    Assert-Status 404 Get "$publicVideo/0" $null $null
    Sql "UPDATE washgo.order_ratings SET is_deleted=false WHERE id='$($ratingIds[0])';" | Out-Null
    Visibility $ratingIds[0] $true
    Assert-Status 404 Get $publicImage $null $null
    if ((Call-Api Get '/customer/reviews/summary' $null $null).data.total -ne ($guestBaseline.total+1)) { throw 'Hidden guest review still included in summary.' }
    Visibility $ratingIds[0] $false
    if ((Review $ratingIds[0]).guestApprovedAt -eq $null) { throw 'Hide/Show dropped the publication milestones.' }
    # Older ratings published for Customers before the guest scope existed are public for guests too; the migration
    # SyncGuestReviewPublication copies the milestone (same statement, limited to the fixture).
    Sql "UPDATE washgo.order_ratings SET guest_approved_at=NULL, guest_approved_by=NULL WHERE id='$($ratingIds[1])';" | Out-Null
    if ((Call-Api Get '/customer/reviews/summary' $null $null).data.total -ne ($guestBaseline.total+2)) { throw 'Legacy Customer publication hidden from guests.' }
    Sql "UPDATE washgo.order_ratings SET guest_approved_at=public_approved_at, guest_approved_by=public_approved_by WHERE public_approved_at IS NOT NULL AND guest_approved_at IS NULL AND id='$($ratingIds[1])';" | Out-Null
    if (!(Review $ratingIds[1]).guestApprovedAt) { throw 'Backfill did not set the guest milestone.' }
    # Batch "Duyệt và công khai": every audience in one action; the old Publish keeps its content-only meaning.
    $batchKey=[Guid]::NewGuid().ToString()
    $batch=@{operationId=$batchKey;action='PublishPublic';items=@(@{id="$($ratingIds[2])";expectedVersion=(Review $ratingIds[2]).version})}
    $result=(Call-Api Post '/rating/batch' $batch $admin).data
    $row=@($result.items)[0]
    $published=Review $ratingIds[2]
    if ($row.outcome -ne 'Changed' -or !$published.contentApprovedAt -or !$published.publicApprovedAt -or !$published.guestApprovedAt) { throw 'Batch publish did not publish every scope.' }
    if ((Call-Api Get '/customer/reviews/summary' $null $null).data.total -ne ($guestBaseline.total+3)) { throw 'Batch-published review missing for guests.' }
    $again=(Call-Api Post '/rating/batch' $batch $admin).data
    if ((@($again.items)[0] | ConvertTo-Json -Compress) -ne ($row | ConvertTo-Json -Compress)) { throw 'Batch replay changed the result.' }
    $reused=$batch.Clone(); $reused.action='Publish'
    Assert-Status 409 Post '/rating/batch' $reused $admin
    $lookup=(Call-Api Get "/admin-operations/Rating/$batchKey" $null $admin).data
    if ($lookup.state -ne 'Completed') { throw 'Batch publish lookup not completed.' }
    # Guest flag must take part in the idempotency fingerprint.
    $mismatch=$guestPublish.Clone();$mismatch.publishForGuests=$false
    Assert-Status 409 Post "/rating/$($ratingIds[0])/publish" $mismatch $admin
    foreach($path in @('/customer/me','/notification/','/policy/customer')) { Assert-Status 401 Get $path $null $null }
    Assert-Status 401 Put '/customer/me' @{} $null
    Assert-Status 401 Post '/wash-order/' @{} $null
    # Content-type routing runs before authorization: send the same valid multipart
    # fixture without a JWT so this checks authentication, not JSON rejection (415).
    $uploadStatus = try {
        $null = Invoke-RestMethod -Uri "$BaseUrl/files/images" -Method Post -ContentType "multipart/form-data; boundary=$boundary" -Body ([byte[]]($prefix+$image+$suffix))
        200
    } catch {
        if ($null -eq $_.Exception.Response) { throw }
        [int]$_.Exception.Response.StatusCode
    }
    if ($uploadStatus -ne 401) { throw "Expected HTTP 401 for anonymous POST /files/images (multipart), received $uploadStatus." }
    Assert-Status 401 Post '/payment/create-url' @{} $null
    Assert-Status 401 Post '/policy/customer/acknowledge' @{} $null
    Assert-Status 401 Post "/rating/$($ratingIds[0])/publish" @{publishForGuests=$true} $null
    Assert-Status 403 Post "/rating/$($ratingIds[0])/publish" @{publishForGuests=$true} $customer
    foreach($path in @('/customer/reviews?take=21','/customer/reviews?stars=0','/customer/reviews?page=0','/customer/reviews?serviceId=x','/customer/reviews/summary?stars=5')) { Assert-Status 400 Get $path $null $null }
    if ((Call-Api Get '/customer/reviews/summary' $null $admin).data.total -ne ($guestBaseline.total+3)) { throw 'Staff public feed differs from the public scope.' }
    Assert-Status 404 Get "/customer/reviews/$($mine[0].id)/images/0" $null $customer
    $safe="visible$run";$secret="internal$run"
    Sql @"
INSERT INTO washgo.notifications (id,user_id,type,title,content,link_type,message_key,is_read,is_deleted,created_on,modified_on) VALUES
('$($notes[0])','$owner',1,'Fixture','$safe','order',NULL,false,false,extract(epoch from now())::bigint,extract(epoch from now())::bigint),
('$($notes[1])','$owner',11,'$secret','$secret warehouse address','order',NULL,false,false,extract(epoch from now())::bigint,extract(epoch from now())::bigint),
('$($notes[2])','$owner',6,'$secret','$secret warehouse address','order','paymentSucceeded.storage.customer',true,false,extract(epoch from now())::bigint,extract(epoch from now())::bigint),
('$($notes[3])','$($sessions.Admin.user.id)',1,'Fixture','$safe','order',NULL,false,false,extract(epoch from now())::bigint,extract(epoch from now())::bigint);
"@ | Out-Null
    $found=(Call-Api Post '/notification/filter' @{keyword=$safe;take=1;page=1} $customer).data
    if($found.total -ne 1 -or $found.items[0].id -ne "$($notes[0])"){throw 'Safe order-content search or owner scope wrong.'}
    if((Call-Api Post '/notification/filter' @{keyword=$secret} $customer).data.total -ne 0){throw 'Search/count leaked a protected legacy title/content.'}
    # Exact text returned to the client must also be searchable in SQL, before paging/count.
    $inbox=(Call-Api Get '/notification/?page=1&take=100' $null $customer)
    $safeRow=@($inbox.list|Where-Object{$_.id -eq "$($notes[1])"})[0]
    if(!$safeRow -or $safeRow.content -match $secret){throw 'Legacy content projection unsafe.'}
    $byVisible=(Call-Api Post '/notification/filter' @{keyword=$safeRow.content.Substring(0,[Math]::Min(80,$safeRow.content.Length));types=@(11);take=1} $customer).data
    if($byVisible.total -lt 1 -or !$byVisible.items[0].content.Contains($safeRow.content)){throw 'Query and visible content use different privacy rules.'}
    if((Call-Api Post '/notification/filter' @{keyword=$safe;types=@(11)} $customer).data.total -ne 0){throw 'Type filter lost after keyword projection.'}
    if((Call-Api Post '/notification/filter' @{keyword=$safe;unreadOnly=$true;fromDate=0;toDate=1} $customer).data.total -ne 0){throw 'Date/unread guards lost after safe search.'}
    Write-Output 'PASS: publication for Customers/guests, approval and replay, anonymous image/video aliases, MP4/WebM/MOV, legacy video re-approval, removed/invalid media, paging and safe notification search.'
}
finally {
    $ids=($notes|ForEach-Object{"'$_'"})-join ',';Sql "DELETE FROM washgo.notifications WHERE id IN ($ids);" | Out-Null
    if($orderIds.Count){$ids=($orderIds|ForEach-Object{"'$_'"})-join ',';Sql "DELETE FROM washgo.order_ratings WHERE order_id IN ($ids); DELETE FROM washgo.orders WHERE id IN ($ids);"|Out-Null}
    if($lockerId){Sql "UPDATE washgo.locker_slots SET status=1,is_deleted=true WHERE locker_id='$lockerId'; UPDATE washgo.lockers SET available_slots=1,status=2,is_deleted=true WHERE id='$lockerId';"|Out-Null}
    foreach($session in $sessions.Values){if($session.accessToken){try{Call-Api Post '/auth/logout' @{refreshToken=$session.refreshToken} $session.accessToken|Out-Null}catch{}}}
}
