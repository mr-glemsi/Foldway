namespace Foldway.Core.Models;

public sealed class ConversionJob
{
    public ConversionJob(
        ConversionRequest request,
        string engineId,
        ExecutionLane lane)
    {
        Id = Guid.NewGuid();
        Request = request;
        EngineId = engineId;
        Lane = lane;
        OutputPath = request.OutputPath;
    }

    public Guid Id { get; }
    public ConversionRequest Request { get; }
    public string EngineId { get; }
    public ExecutionLane Lane { get; }
    public ConversionJobStatus Status { get; set; } = ConversionJobStatus.Queued;
    public double Progress { get; set; }
    public string? Stage { get; set; }
    public string? ErrorMessage { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string OutputPath { get; set; }
    public CancellationTokenSource CancellationTokenSource { get; } = new();
}
