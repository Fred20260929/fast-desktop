param(
    [switch]$GenInteropOnly,
    [switch]$BuildBenchOnly
)

$ErrorActionPreference = "Stop"
$base = $PSScriptRoot
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wm = "C:\Windows\System32\WinMetadata"
$csc = "$fw\csc.exe"
$interop = "$base\Interop.UIAutomationCore.dll"

if (!(Test-Path $csc)) {
    throw "Missing C# compiler (.NET Framework 4.x): $csc"
}

function Generate-UiaInterop {
    Add-Type -TypeDefinition @"
using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

public sealed class UiaTlbSink : ITypeLibImporterNotifySink {
    public void ReportEvent(ImporterEventKind eventKind, int eventCode, string eventMsg) {}
    public Assembly ResolveRef(object typeLib) { return null; }
}

public static class UiaInteropGen {
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode)]
    private static extern int LoadTypeLibEx(string szFile, int regkind, out ITypeLib pptlib);

    public static void Build(string tlbPath, string outFileName) {
        ITypeLib tlb;
        int hr = LoadTypeLibEx(tlbPath, 2, out tlb);
        if (hr != 0 || tlb == null) {
            throw new Exception("LoadTypeLibEx failed hr=0x" + hr.ToString("X8"));
        }
        try {
            TypeLibConverter conv = new TypeLibConverter();
            AssemblyBuilder ab = conv.ConvertTypeLibToAssembly(
                tlb,
                outFileName,
                TypeLibImporterFlags.SafeArrayAsSystemArray,
                new UiaTlbSink(),
                null,
                null,
                "UiaCore",
                new Version(1, 0, 0, 0)
            );
            ab.Save(outFileName);
        } finally {
            Marshal.ReleaseComObject(tlb);
        }
    }
}
"@
    $prevDir = [System.Environment]::CurrentDirectory
    [System.Environment]::CurrentDirectory = $base
    try {
        [UiaInteropGen]::Build("C:\Windows\System32\UIAutomationCore.dll", "Interop.UIAutomationCore.dll")
    } finally {
        [System.Environment]::CurrentDirectory = $prevDir
    }
    Write-Host ("INTEROP_BUILT=" + (Test-Path $interop) + " size=" + (Get-Item $interop).Length)
}

if (!(Test-Path $interop) -or $GenInteropOnly) {
    Generate-UiaInterop
}

if ($GenInteropOnly) {
    exit 0
}

if (!$BuildBenchOnly) {
    $srcDir = "$base\src"
    $outExe = "$base\fast-desktop-v6.exe"
    & $csc /nologo /unsafe /optimize+ /platform:x64 /target:exe /out:"$outExe" `
        /r:System.dll `
        /r:System.Core.dll `
        /r:System.Drawing.dll `
        /r:System.Windows.Forms.dll `
        /r:System.Web.Extensions.dll `
        /r:System.Runtime.dll `
        /r:"$interop" `
        /r:"$fw\System.Runtime.WindowsRuntime.dll" `
        /r:"$wm\Windows.Foundation.winmd" `
        /r:"$wm\Windows.Globalization.winmd" `
        /r:"$wm\Windows.Graphics.winmd" `
        /r:"$wm\Windows.Media.winmd" `
        /r:"$wm\Windows.Security.winmd" `
        /r:"$wm\Windows.Storage.winmd" `
        "$srcDir\NativeWin32.cs" `
        "$srcDir\Uia3Service.cs" `
        "$srcDir\OcrService.cs" `
        "$srcDir\TemplateService.cs" `
        "$srcDir\CdpBridge.cs" `
        "$srcDir\ComBridge.cs" `
        "$srcDir\AndroidBridge.cs" `
        "$srcDir\StepRunner.cs" `
        "$srcDir\Program.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "fast-desktop-v6.exe compilation failed with exit code $LASTEXITCODE"
    }
    Write-Host ("V6_BUILD_OK=" + $outExe + " size=" + (Get-Item $outExe).Length)
}

if (Test-Path "$base\bench\TestApp.cs") {
    & $csc /nologo /optimize+ /platform:x64 /target:winexe /out:"$base\bench\TestApp.exe" `
        /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        "$base\bench\TestApp.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "TestApp.exe compilation failed with exit code $LASTEXITCODE"
    }
    Write-Host "TESTAPP_BUILD_OK=$base\bench\TestApp.exe"
}

if (Test-Path "$base\bench\WpfTestApp.cs") {
    & $csc /nologo /optimize+ /platform:x64 /target:winexe /out:"$base\bench\WpfTestApp.exe" `
        /r:System.Core.dll /r:System.Xaml.dll `
        /r:"$fw\WPF\PresentationCore.dll" /r:"$fw\WPF\PresentationFramework.dll" /r:"$fw\WPF\WindowsBase.dll" `
        "$base\bench\WpfTestApp.cs"
    if ($LASTEXITCODE -ne 0) {
        throw "WpfTestApp.exe compilation failed with exit code $LASTEXITCODE"
    }
    Write-Host "WPFTESTAPP_BUILD_OK=$base\bench\WpfTestApp.exe"
}
