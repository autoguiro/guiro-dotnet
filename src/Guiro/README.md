# Guiro

.NET client for [guiro](https://github.com/autoguiro/guiro), a tool that reads and drives any desktop GUI
(Windows UI Automation, Linux AT-SPI, macOS Accessibility, in-process probes, CDP, OCR).
Tests talk to `guiro serve` over its local HTTP API; the package finds or downloads the guiro binary
itself and says so on stderr.

```csharp
await using var app = await GuiroApp.LaunchAsync("/opt/kaspersky/kesl/libexec/kesl-gui");
await app.Locator("button[name=\"View\"]").InvokeAsync();
await app.Locator("*[name=\"Protection Center\"]").WaitAsync();
```

xUnit fixtures: package `Guiro.Xunit`. NUnit and MSTest: see the repository README.
