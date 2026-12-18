using System.Text.Json;
using Aegis.Core;

namespace Aegis.UI;

public partial class App : System.Windows.Application
{
    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(argument =>
                string.Equals(argument, "--ipc-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = 1;
            try
            {
                var response = await ServicePipeClient.SendCommandAsync(
                    $"{ServiceProtocol.SetApplicationsCommand} []");
                using var document = JsonDocument.Parse(response);
                if (document.RootElement.TryGetProperty("ok", out var okValue) &&
                    okValue.ValueKind == JsonValueKind.True)
                {
                    exitCode = 0;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"Aegis UI IPC self-test failed: {ex}");
            }

            Shutdown(exitCode);
            return;
        }

        if (e.Args.Any(argument =>
                string.Equals(argument, "--domain-policy-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            var exitCode = 1;
            var stage = "prepare";
            var diagnosticPath = Path.Combine(Path.GetTempPath(), "Aegis.DomainPolicySelfTest.log");
            try
            {
                if (File.Exists(diagnosticPath))
                    File.Delete(diagnosticPath);

                stage = "save domain policy";
                var rules = new[]
                {
                    new DomainPolicyRule("blocked.example", DomainPolicyAction.Block),
                    new DomainPolicyRule("allowed.blocked.example", DomainPolicyAction.Allow)
                };

                var setResponse = await ServicePipeClient.SendCommandAsync(
                    $"{ServiceProtocol.SetDomainPolicyCommand} {JsonSerializer.Serialize(rules)}");
                using var setDocument = JsonDocument.Parse(setResponse);
                var setRoot = setDocument.RootElement;
                if (!setRoot.TryGetProperty("ok", out var setOk) ||
                    setOk.ValueKind != JsonValueKind.True ||
                    !setRoot.TryGetProperty("accepted", out var accepted) ||
                    accepted.GetInt32() != rules.Length ||
                    !setRoot.TryGetProperty("domainEnforcementEnabled", out var enforcement) ||
                    enforcement.ValueKind != JsonValueKind.False)
                {
                    throw new InvalidOperationException($"The service did not accept the domain policy in evaluation-only mode. Response: {setResponse}");
                }

                stage = "evaluate block rule";
                var blockResponse = await ServicePipeClient.SendCommandAsync(
                    $"{ServiceProtocol.EvaluateDomainCommand} {JsonSerializer.Serialize(new DomainPolicyEvaluationRequest("ads.blocked.example"))}");
                using var blockDocument = JsonDocument.Parse(blockResponse);
                var blockRoot = blockDocument.RootElement;
                if (!blockRoot.TryGetProperty("ok", out var blockOk) ||
                    blockOk.ValueKind != JsonValueKind.True ||
                    !blockRoot.TryGetProperty("decision", out var blockDecision) ||
                    !blockDecision.TryGetProperty("isBlocked", out var blocked) ||
                    blocked.ValueKind != JsonValueKind.True)
                {
                    throw new InvalidOperationException($"The service did not evaluate a matching block rule. Response: {blockResponse}");
                }

                stage = "evaluate allow exception";
                var allowResponse = await ServicePipeClient.SendCommandAsync(
                    $"{ServiceProtocol.EvaluateDomainCommand} {JsonSerializer.Serialize(new DomainPolicyEvaluationRequest("allowed.blocked.example"))}");
                using var allowDocument = JsonDocument.Parse(allowResponse);
                var allowRoot = allowDocument.RootElement;
                if (!allowRoot.TryGetProperty("ok", out var allowOk) ||
                    allowOk.ValueKind != JsonValueKind.True ||
                    !allowRoot.TryGetProperty("decision", out var allowDecision) ||
                    !allowDecision.TryGetProperty("isBlocked", out var allowed) ||
                    allowed.ValueKind != JsonValueKind.False)
                {
                    throw new InvalidOperationException($"The service did not honor the explicit domain allow exception. Response: {allowResponse}");
                }

                stage = "read saved domain policy";
                var getResponse = await ServicePipeClient.SendCommandAsync(ServiceProtocol.GetDomainPolicyCommand);
                using var getDocument = JsonDocument.Parse(getResponse);
                var getRoot = getDocument.RootElement;
                if (!getRoot.TryGetProperty("ok", out var getOk) ||
                    getOk.ValueKind != JsonValueKind.True ||
                    !getRoot.TryGetProperty("rules", out var savedRules) ||
                    savedRules.GetArrayLength() != rules.Length)
                {
                    throw new InvalidOperationException($"The service did not return the saved domain policy. Response: {getResponse}");
                }

                exitCode = 0;
            }
            catch (Exception ex)
            {
                var diagnostic = $"Stage: {stage}{Environment.NewLine}{ex}";
                try
                {
                    File.WriteAllText(diagnosticPath, diagnostic);
                }
                catch
                {
                    // Preserve the non-zero test exit code even if diagnostics cannot be written.
                }
                System.Diagnostics.Trace.WriteLine($"Aegis domain policy self-test failed: {diagnostic}");
            }

            Shutdown(exitCode);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }
}
