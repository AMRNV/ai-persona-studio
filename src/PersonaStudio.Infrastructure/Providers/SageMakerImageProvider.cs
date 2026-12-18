using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SageMakerRuntime;
using Amazon.SageMakerRuntime.Model;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Common;

namespace PersonaStudio.Infrastructure.Providers;

public sealed class GpuOptions
{
    public const string SectionName = "Gpu";

    /// <summary>"Mock" or "SageMaker". Mock in Real mode keeps generation fake while storage is real.</summary>
    public string Provider { get; set; } = "Mock";

    /// <summary>SageMaker async endpoint name (infra/aws/gpu.yaml output).</summary>
    public string? EndpointName { get; set; }

    public string Region { get; set; } = "ca-central-1";

    /// <summary>Prefix in the NSFW bucket for job payloads and results. Jobs hold prompts, so they stay in S3.</summary>
    public string JobPrefix { get; set; } = "sagemaker/";

    /// <summary>How long the endpoint may work on one job (SageMaker async allows up to an hour).</summary>
    public int InvocationTimeoutSeconds { get; set; } = 3600;
}

/// <summary>
/// Runs jobs on a SageMaker asynchronous inference endpoint (ADR-0004, ADR-0011). The job JSON is written
/// to S3, the endpoint is invoked with its location, and the result or failure object is read back from
/// S3 when polled. The endpoint scales to zero, so the first job of a batch waits for a cold start.
/// </summary>
public sealed class SageMakerImageProvider(IAmazonSageMakerRuntime runtime, IAmazonS3 s3, string bucket, GpuOptions options) : IImageGenerationProvider
{
    private const char Separator = '|';

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Every field is required: a result missing, say, faceDetected must fail, not default to "no face".
    private static readonly JsonSerializerOptions ResultJson = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    public string Name => "sagemaker";

    public async Task<string> SubmitAsync(ImageJob job, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.EndpointName))
        {
            throw new InvalidOperationException("Gpu:EndpointName is not set.");
        }

        var key = $"{Prefix}in/{job.RunId:N}.json";
        await s3.PutObjectAsync(
            new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = JsonSerializer.Serialize(ToWire(job), Json), ContentType = "application/json" },
            cancellationToken);

        var response = await runtime.InvokeEndpointAsyncAsync(
            new InvokeEndpointAsyncRequest
            {
                EndpointName = options.EndpointName,
                InputLocation = $"s3://{bucket}/{key}",
                ContentType = "application/json",
                InferenceId = job.RunId.ToString("N"),
                InvocationTimeoutSeconds = options.InvocationTimeoutSeconds,
            },
            cancellationToken);

        return string.Join(Separator, KeyOf(response.OutputLocation), KeyOf(response.FailureLocation));
    }

    public async Task<ImageJobResult> GetResultAsync(string jobId, CancellationToken cancellationToken)
    {
        var parts = jobId.Split(Separator);
        if (parts.Length != 2)
        {
            return new ImageJobResult(jobId, ImageJobStatus.Failed, [], "Not a SageMaker job id.");
        }

        if (await TryReadAsync(parts[0], cancellationToken) is { } output)
        {
            try
            {
                var result = JsonSerializer.Deserialize<WireResult>(output, ResultJson)!;
                return new ImageJobResult(jobId, ImageJobStatus.Succeeded, [.. result.Outputs.Select(FromWire)], null);
            }
            catch (JsonException e)
            {
                return new ImageJobResult(jobId, ImageJobStatus.Failed, [], Trim($"The worker's result is malformed: {e.Message}"));
            }
        }

        if (await TryReadAsync(parts[1], cancellationToken) is { } failure)
        {
            return new ImageJobResult(jobId, ImageJobStatus.Failed, [], ErrorFrom(failure));
        }

        return new ImageJobResult(jobId, ImageJobStatus.Running, [], null);
    }

    private string Prefix => options.JobPrefix.EndsWith('/') || options.JobPrefix.Length == 0 ? options.JobPrefix : options.JobPrefix + "/";

    private string KeyOf(string? s3Uri)
    {
        // s3://bucket/key — results must land in the same (NSFW) bucket the app reads.
        var expected = $"s3://{bucket}/";
        if (s3Uri is null || !s3Uri.StartsWith(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The endpoint writes results outside s3://{bucket}; check its async output configuration.");
        }

        return s3Uri[expected.Length..];
    }

    private async Task<string?> TryReadAsync(string key, CancellationToken cancellationToken)
    {
        if (key.Length == 0)
        {
            return null;
        }

        try
        {
            using var response = await s3.GetObjectAsync(bucket, key, cancellationToken);
            using var reader = new StreamReader(response.ResponseStream);
            return await reader.ReadToEndAsync(cancellationToken);
        }
        catch (AmazonS3Exception e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static string ErrorFrom(string failure)
    {
        try
        {
            using var doc = JsonDocument.Parse(failure);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String)
            {
                return Trim(error.GetString()!);
            }
        }
        catch (JsonException)
        {
            // Not JSON: SageMaker's own failure text.
        }

        return Trim(failure);
    }

    private static string Trim(string text) => text.Length <= 500 ? text : text[..500];

    internal static WireJob ToWire(ImageJob job) => new(
        job.RunId.ToString("N"),
        job.WorkflowName,
        job.TargetRating == ContentRating.Nsfw ? "nsfw" : "sfw",
        job.Inputs,
        [.. job.Outputs.Select(o => new WireTarget(o.Index, o.NsfwKey, o.NsfwUploadUrl.AbsoluteUri, o.SfwKey, o.SfwUploadUrl?.AbsoluteUri))]);

    internal static ImageOutput FromWire(WireOutput o) => new(
        o.Index,
        o.StoredInNsfwStore,
        o.StorageKey,
        // Anything but a plain "sfw" is NSFW: the gate fails closed on the rating too.
        string.Equals(o.ClassifiedRating, "sfw", StringComparison.OrdinalIgnoreCase) ? ContentRating.Sfw : ContentRating.Nsfw,
        o.RatingUncertain,
        o.FaceDetected,
        o.FaceAgeEstimates,
        o.Width,
        o.Height,
        o.LooksBlank);

    internal sealed record WireJob(string RunId, string Workflow, string TargetRating, IReadOnlyDictionary<string, string> Inputs, IReadOnlyList<WireTarget> Outputs);

    internal sealed record WireTarget(int Index, string NsfwKey, string NsfwUploadUrl, string? SfwKey, string? SfwUploadUrl);

    internal sealed record WireResult([property: JsonPropertyName("run_id")] string RunId, IReadOnlyList<WireOutput> Outputs);

    internal sealed record WireOutput(
        int Index,
        bool StoredInNsfwStore,
        string StorageKey,
        string ClassifiedRating,
        bool RatingUncertain,
        bool FaceDetected,
        IReadOnlyList<double> FaceAgeEstimates,
        int Width,
        int Height,
        bool LooksBlank);
}
