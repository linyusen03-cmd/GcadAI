using GcadAI.Core;
using GcadAI.Protocol;

namespace GcadAI.Tests;

/// <summary>Different pipe prefix, disposable fake document, and no host references.</summary>
internal static class OfflineServer
{
    public static async Task RunAsync()
    {
        string path = Path.GetFullPath("sandbox/rack-demo.dwg");
        var host = new Identity(Guid.NewGuid().ToString("N"), Environment.ProcessId, path);
        var broker = new Broker(host);
        var plans = new Plans(TimeProvider.System);
        var drawing = new MemoryDrawing();
        var target = new Target(host.SessionId, "offline-doc", path, "model");
        var server = new PipeServer(broker, (name, data) =>
        {
            if (name == "pipe_error") Console.Error.WriteLine(data);
        }, test: true);
        Console.WriteLine(server.Name);
        // Console.In is synchronized and may block in ReadLineAsync on Windows.
        var stop = Task.Run(Console.ReadLine);
        while (!stop.IsCompleted)
        {
            if (broker.Pending is { } job)
            {
                job.Run(j =>
                {
                    var r = j.Request;
                    if (r.Action is "status" or "discover" or "documents")
                        return new
                        {
                            fixture = "fake",
                            active = new
                            {
                                target,
                                documentCount = 1,
                                isActive = true,
                                cmdActive = 0,
                                isReadOnly = false,
                                unit = "mm",
                                revision = drawing.Revision,
                                dbmod = drawing.Commits == 0 ? 0 : 1
                            },
                            commits = drawing.Commits
                        };
                    Binding.Check(host, r, new(host.SessionId, target.DocumentId, path, true, true,
                        false, true, 1, 0, "", 5, "mm", drawing.Revision));
                    switch (r.Action)
                    {
                        case "query":
                        case "verify": return drawing.Read().Project(r.Handles, drawing.Revision);
                        case "validate":
                            drawing.Read().Validate(r.Operations!);
                            return new
                            {
                                validationId = plans.Issue(r, drawing.Revision),
                                modelCount = drawing.Rows.Count,
                                operationCount = r.Operations!.Length,
                                revision = drawing.Revision
                            };
                        case "apply":
                            plans.Consume(r, drawing.Revision);
                            var applied = Batch.Apply(drawing, j);
                            if (r.RequestId.StartsWith("slow-", StringComparison.Ordinal)) Thread.Sleep(350);
                            return applied;
                        case "prompt":
                            for (int i = 0; i < 100; i++)
                            {
                                j.CheckCancellation();
                                Thread.Sleep(10);
                            }
                            return new { frame = "WCS", points = new[] { new[] { 1, 2, 0 } } };
                        default: throw new Rejection("UNSUPPORTED", "Offline stub");
                    }
                }, e => Console.Error.WriteLine(e));
            }
            await Task.Delay(5);
        }
        server.Stop();
        await server.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
