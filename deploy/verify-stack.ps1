# Verifies the running dev stack: sign-in through the API's own issuer (password, then a one-time code; DEC-114), the code flow
# with PKCE, token claims, and tenant isolation via the API.
# SYNTHETIC development check only. Usage: powershell -File deploy/verify-stack.ps1 -EnvFile .env [-User alice]
# The API refuses an account's last accepted code again; if this user signed in during the last 30 seconds, wait for a new code.
param([string]$EnvFile, [string]$User = 'alice')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$api = 'http://localhost:8081'
$cfg = @{}
Get-Content $EnvFile | Where-Object { $_ -match '^\w+=' } | ForEach-Object { $k, $v = $_ -split '=', 2; $cfg[$k] = $v }

function Get-Totp([string]$secret) {
    $key = [Text.Encoding]::UTF8.GetBytes($secret)
    $counter = [long][Math]::Floor(([DateTimeOffset]::UtcNow.ToUnixTimeSeconds()) / 30)
    $bytes = [BitConverter]::GetBytes($counter); [Array]::Reverse($bytes)
    $hmac = New-Object Security.Cryptography.HMACSHA1 (, $key)
    $h = $hmac.ComputeHash($bytes)
    $o = $h[19] -band 0x0f
    $bin = (($h[$o] -band 0x7f) -shl 24) -bor (($h[$o + 1] -band 0xff) -shl 16) -bor (($h[$o + 2] -band 0xff) -shl 8) -bor ($h[$o + 3] -band 0xff)
    ($bin % 1000000).ToString('000000')
}

function ConvertTo-Base64Url([byte[]]$bytes) { [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_') }

function Decode-Jwt([string]$jwt) {
    $p = $jwt.Split('.')[1].Replace('-', '+').Replace('_', '/')
    switch ($p.Length % 4) { 2 { $p += '==' } 3 { $p += '=' } }
    [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($p)) | ConvertFrom-Json
}

# One client with a cookie jar (the sign-in cookie) that does not follow redirects, so the authorization code can be read.
$handler = New-Object Net.Http.HttpClientHandler
$handler.AllowAutoRedirect = $false
$handler.CookieContainer = New-Object Net.CookieContainer
$http = New-Object Net.Http.HttpClient($handler)

function Send-Step([string]$path, [hashtable]$body) {
    $request = New-Object Net.Http.HttpRequestMessage([Net.Http.HttpMethod]::Post, "$api/api/v1/account$path")
    $request.Headers.Add('X-Requested-With', 'TrustedInventory')
    $request.Content = New-Object Net.Http.StringContent(($body | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
    $response = $http.SendAsync($request).Result
    $text = $response.Content.ReadAsStringAsync().Result
    if (-not $response.IsSuccessStatusCode) { throw "$path refused: $([int]$response.StatusCode) $text" }
    $text | ConvertFrom-Json
}

try {
    $step = Send-Step '/sign-in' @{ login = $User; password = $cfg.TI_DEV_USER_PASSWORD }
    "sign-in: next step $($step.step)"
    $step = Send-Step '/sign-in/second-factor' @{ code = (Get-Totp $cfg.TI_DEV_OTP_SECRET) }
    "second factor: $($step.step)"

    $random = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($random)
    $verifier = ConvertTo-Base64Url $random
    $challenge = ConvertTo-Base64Url ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::ASCII.GetBytes($verifier)))
    $redirect = 'http://localhost:5173/callback'
    $query = "client_id=trustedinventory-pwa&response_type=code&scope=openid&redirect_uri=$([Uri]::EscapeDataString($redirect))" +
        "&code_challenge=$challenge&code_challenge_method=S256&state=verify-stack"
    $authorize = $http.GetAsync("$api/connect/authorize?$query").Result
    $location = $authorize.Headers.Location
    if (-not $location -or $location.OriginalString -notmatch '[?&]code=([^&]+)') { throw "authorize gave no code: $([int]$authorize.StatusCode) $location" }
    $code = [Uri]::UnescapeDataString($Matches[1])
    $form = New-Object 'System.Collections.Generic.Dictionary[string,string]'
    $form['grant_type'] = 'authorization_code'; $form['code'] = $code; $form['code_verifier'] = $verifier
    $form['client_id'] = 'trustedinventory-pwa'; $form['redirect_uri'] = $redirect
    $tokenResponse = $http.PostAsync("$api/connect/token", (New-Object Net.Http.FormUrlEncodedContent($form))).Result
    $tokenText = $tokenResponse.Content.ReadAsStringAsync().Result
    if (-not $tokenResponse.IsSuccessStatusCode) { throw "token refused: $([int]$tokenResponse.StatusCode) $tokenText" }
    $token = $tokenText | ConvertFrom-Json
} catch {
    "sign-in failed: $($_.Exception.Message)"
    return
}
$claims = Decode-Jwt $token.access_token
"token: iss=$($claims.iss) aud=$(($claims.aud) -join ',') sub=$($claims.sub) amr=$(($claims.amr) -join ',')"

$h = @{ Authorization = "Bearer $($token.access_token)" }
if ($env:TI_VERIFY_CREATE) {
    $r = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "$api/api/v1/warehouses" -ContentType 'application/json' `
        -Headers ($h + @{ 'X-Tenant-Id' = '10000000-0000-4000-8000-00000000000a' }) -Body $env:TI_VERIFY_CREATE
    "POST /api/v1/warehouses: $($r.StatusCode) ETag=$($r.Headers.ETag)"
}
foreach ($call in @(
    @{ name = 'GET /api/v1/me'; uri = "$api/api/v1/me"; headers = $h },
    @{ name = 'GET /api/v1/warehouses (tenant A)'; uri = "$api/api/v1/warehouses"; headers = ($h + @{ 'X-Tenant-Id' = '10000000-0000-4000-8000-00000000000a' }) },
    @{ name = 'GET /api/v1/warehouses (tenant B)'; uri = "$api/api/v1/warehouses"; headers = ($h + @{ 'X-Tenant-Id' = '10000000-0000-4000-8000-00000000000b' }) })) {
    try {
        $r = Invoke-WebRequest -UseBasicParsing -Uri $call.uri -Headers $call.headers
        "$($call.name): $($r.StatusCode) $($r.Content.Substring(0, [Math]::Min(300, $r.Content.Length)))"
    } catch {
        "$($call.name): $($_.Exception.Response.StatusCode.value__) $($_.ErrorDetails.Message)"
    }
}
