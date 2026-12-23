using Aegis.Capture;
using Aegis.Inference;

namespace Aegis.Desktop;

/// <summary>
/// Minimal desktop/tray scaffold entrypoint.
/// Cross-platform buildable on net8.0; interactive Windows tray/WGC UI wiring requires a live Windows session.
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var capture = new WindowsGraphicsCaptureAdapterStub();
        var classifier = new FailClosedUnverifiedClassifier();

        Console.WriteLine("Aegis-Windows Desktop Scaffold (fail-closed planning/foundation build)");
        Console.WriteLine($"Whole-desktop capture fallback enabled: {capture.AllowWholeDesktopFallback}");
        Console.WriteLine($"Approved local model ready: {classifier.IsModelReady}");
        Console.WriteLine("Status: DegradedFailClosed (no verified local ONNX model configured; no enforcement active).");
        return 0;
    }
}
