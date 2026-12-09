; Shared Prerequisite Manifest for Meloberry & MELOMG Inno Setup 6 Installers
; Verified against official Microsoft release metadata (2026-12-09).

#define DotNet10RuntimeVersion "10.0.16"
#define DotNet10RuntimeUrl "https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-runtime-10.0.16-win-x64.exe"
#define DotNet10RuntimeFile "dotnet-runtime-10.0.16-win-x64.exe"
#define DotNet10RuntimeSha256 "259da996c3c0a53e785602978964f4ded48eda3e108cef27b3b0c0d8d74befa1"
#define DotNet10RuntimeArgs "/install /quiet /norestart"
#define DotNet10ManualUrl "https://dotnet.microsoft.com/en-us/download/dotnet/10.0"

#define WebView2RuntimeUrl "https://go.microsoft.com/fwlink/p/?LinkId=2124703"
#define WebView2RuntimeFile "MicrosoftEdgeWebview2Setup.exe"
; Evergreen bootstrapper URL rotates on Microsoft updates; rely on HTTPS + Microsoft Authenticode signature.
#define WebView2RuntimeSha256 ""
#define WebView2RuntimeArgs "/silent /install"
#define WebView2ManualUrl "https://developer.microsoft.com/en-us/microsoft-edge/webview2/"
