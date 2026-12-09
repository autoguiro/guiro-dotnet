# Hangui

.NET client for [hangui](https://github.com/insigmo/hangui), a tool that reads and drives any desktop GUI
(Windows UI Automation, Linux AT-SPI, macOS Accessibility, in-process probes, CDP, OCR).
Tests talk to `hangui serve` over its local HTTP API; the package finds or downloads the hangui binary
itself and says so on stderr.

```csharp
await using var app = await HanguiApp.LaunchAsync("/opt/kaspersky/kesl/libexec/kesl-gui");
await app.Locator("button[name=\"View\"]").InvokeAsync();
await app.Locator("*[name=\"Protection Center\"]").WaitAsync();
```

xUnit fixtures: package `Hangui.Xunit`. NUnit and MSTest: see the repository README.
