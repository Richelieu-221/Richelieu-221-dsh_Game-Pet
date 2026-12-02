# WebView2 SDK binaries

`Microsoft.Web.WebView2.Core.dll`, `Microsoft.Web.WebView2.WinForms.dll` and
`WebView2Loader.dll` are not committed. Fetch them with:

```powershell
pwsh -File tools\fetch-webview2.ps1
```

That downloads the NuGet package `Microsoft.Web.WebView2 1.0.3351.48`
(8.6 MB) and extracts exactly the three files this build references:

| file | from |
|---|---|
| `Microsoft.Web.WebView2.Core.dll` | `lib/net462/` |
| `Microsoft.Web.WebView2.WinForms.dll` | `lib/net462/` |
| `WebView2Loader.dll` | `runtimes/win-x64/native/` |

The runtime itself (Microsoft Edge WebView2 Runtime) is already installed on
Windows 11; on Windows 10 install it from Microsoft if the panel shows the
"WebView2 没有起来" fallback text.
