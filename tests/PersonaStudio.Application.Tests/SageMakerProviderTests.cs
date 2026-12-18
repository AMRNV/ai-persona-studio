using System.Net;
using System.Reflection;
using System.Text.Json;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SageMakerRuntime;
using Amazon.SageMakerRuntime.Model;
using PersonaStudio.Application.Abstractions;
using PersonaStudio.Domain.Common;
using PersonaStudio.Infrastructure.Providers;
using Xunit;

namespace PersonaStudio.Application.Tests;

public sealed class SageMakerProviderTests
{
    private const string Bucket = "nsfw-bucket";
    private static readonly string ResultFixture = File.ReadAllText(Path.Combine(RepoRoot(), "gpu", "tests", "fixtures", "result.json"));

    private readonly Dictionary<string, string> _objects = new(StringComparer.Ordinal);
    private InvokeEndpointAsyncRequest? _invoked;
    private string _outputPrefix = $"s3://{Bucket}/sagemaker/out/";

    private SageMakerImageProvider Provider()
    {
        var s3 = Fake.Create<IAmazonS3>(new()
        {
            [nameof(IAmazonS3.PutObjectAsync)] = args =>
            {
                var request = (PutObjectRequest)args[0]!;
                _objects[request.Key] = request.ContentBody;
                return Task.FromResult(new PutObjectResponse());
            },
            [nameof(IAmazonS3.GetObjectAsync)] = args =>
            {
                var key = (string)args[1]!;
                if (!_objects.TryGetValue(key, out var body))
                {
                    return Task.FromException<GetObjectResponse>(new AmazonS3Exception("Not Found") { StatusCode = HttpStatusCode.NotFound });
                }

                return Task.FromResult(new GetObjectResponse { ResponseStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(body)) });
            },
        });
        var runtime = Fake.Create<IAmazonSageMakerRuntime>(new()
        {
            [nameof(IAmazonSageMakerRuntime.InvokeEndpointAsyncAsync)] = args =>
            {
                _invoked = (InvokeEndpointAsyncRequest)args[0]!;
                return Task.FromResult(new InvokeEndpointAsyncResponse
                {
                    OutputLocation = $"{_outputPrefix}{_invoked.InferenceId}.out",
                    FailureLocation = $"s3://{Bucket}/sagemaker/failures/{_invoked.InferenceId}.out",
                });
            },
        });
        return new SageMakerImageProvider(runtime, s3, Bucket, new GpuOptions { Provider = "SageMaker", EndpointName = "persona-gpu" });
    }

    private static ImageJob Job(ContentRating rating = ContentRating.Sfw) => new(
        Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"),
        "sdxl-character-v1",
        new Dictionary<string, string> { ["positive_prompt"] = "adult woman", ["image_count"] = "1", ["base_model"] = "sdxl-base-1.0" },
        [new ImageOutputTarget(0, rating == ContentRating.Sfw ? "s0" : null, rating == ContentRating.Sfw ? new Uri("https://blob/s0?sig=a%2Bb") : null, "n0", new Uri("https://s3/n0?X-Amz-Signature=1"))],
        rating);

    [Fact]
    public async Task Submit_writes_the_job_in_the_worker_format_and_invokes_the_endpoint()
    {
        var provider = Provider();
        var jobId = await provider.SubmitAsync(Job(), CancellationToken.None);

        var payload = JsonDocument.Parse(_objects["sagemaker/in/0f8fad5bd9cb469fa16570867728950e.json"]).RootElement;
        Assert.Equal("0f8fad5bd9cb469fa16570867728950e", payload.GetProperty("run_id").GetString());
        Assert.Equal("sdxl-character-v1", payload.GetProperty("workflow").GetString());
        Assert.Equal("sfw", payload.GetProperty("target_rating").GetString());
        Assert.Equal("adult woman", payload.GetProperty("inputs").GetProperty("positive_prompt").GetString());
        var target = payload.GetProperty("outputs")[0];
        Assert.Equal(0, target.GetProperty("index").GetInt32());
        Assert.Equal("n0", target.GetProperty("nsfw_key").GetString());
        Assert.Equal("https://s3/n0?X-Amz-Signature=1", target.GetProperty("nsfw_upload_url").GetString());
        Assert.Equal("https://blob/s0?sig=a%2Bb", target.GetProperty("sfw_upload_url").GetString());

        Assert.Equal("persona-gpu", _invoked!.EndpointName);
        Assert.Equal($"s3://{Bucket}/sagemaker/in/0f8fad5bd9cb469fa16570867728950e.json", _invoked.InputLocation);
        Assert.Equal("sagemaker/out/0f8fad5bd9cb469fa16570867728950e.out|sagemaker/failures/0f8fad5bd9cb469fa16570867728950e.out", jobId);
    }

    [Fact]
    public async Task Nsfw_jobs_carry_no_sfw_target()
    {
        await Provider().SubmitAsync(Job(ContentRating.Nsfw), CancellationToken.None);
        var target = JsonDocument.Parse(_objects.Single().Value).RootElement.GetProperty("outputs")[0];
        Assert.False(target.TryGetProperty("sfw_upload_url", out _));
        Assert.Equal("nsfw", JsonDocument.Parse(_objects.Single().Value).RootElement.GetProperty("target_rating").GetString());
    }

    [Fact]
    public async Task Pending_jobs_are_running_and_results_map_from_the_shared_fixture()
    {
        var provider = Provider();
        var jobId = await provider.SubmitAsync(Job(), CancellationToken.None);
        Assert.Equal(ImageJobStatus.Running, (await provider.GetResultAsync(jobId, CancellationToken.None)).Status);

        _objects[jobId.Split('|')[0]] = ResultFixture;
        var result = await provider.GetResultAsync(jobId, CancellationToken.None);
        Assert.Equal(ImageJobStatus.Succeeded, result.Status);
        var image = Assert.Single(result.Outputs);
        Assert.Equal(new ImageOutput(0, false, "generated/a/b/00-sfw.png", ContentRating.Sfw, false, true, image.FaceAgeEstimates, 832, 1216, false), image);
        Assert.Equal([31.5], image.FaceAgeEstimates);
    }

    [Fact]
    public async Task Failures_report_the_worker_error()
    {
        var provider = Provider();
        var jobId = await provider.SubmitAsync(Job(), CancellationToken.None);
        _objects[jobId.Split('|')[1]] = """{"error":"JobError: Model 'x' isn't in the models bucket (loras)."}""";
        var result = await provider.GetResultAsync(jobId, CancellationToken.None);
        Assert.Equal(ImageJobStatus.Failed, result.Status);
        Assert.Contains("isn't in the models bucket", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("faceDetected")]
    [InlineData("faceAgeEstimates")]
    [InlineData("classifiedRating")]
    public async Task Results_missing_a_safety_field_fail_instead_of_defaulting(string field)
    {
        var provider = Provider();
        var jobId = await provider.SubmitAsync(Job(), CancellationToken.None);
        var node = System.Text.Json.Nodes.JsonNode.Parse(ResultFixture)!;
        node["outputs"]![0]!.AsObject().Remove(field);
        _objects[jobId.Split('|')[0]] = node.ToJsonString();
        Assert.Equal(ImageJobStatus.Failed, (await provider.GetResultAsync(jobId, CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Unknown_ratings_count_as_nsfw()
    {
        var provider = Provider();
        var jobId = await provider.SubmitAsync(Job(), CancellationToken.None);
        _objects[jobId.Split('|')[0]] = ResultFixture.Replace("\"classifiedRating\": \"sfw\"", "\"classifiedRating\": \"maybe\"", StringComparison.Ordinal);
        Assert.Equal(ContentRating.Nsfw, (await provider.GetResultAsync(jobId, CancellationToken.None)).Outputs[0].ClassifiedRating);
    }

    [Fact]
    public async Task Endpoint_writing_outside_the_nsfw_bucket_is_refused()
    {
        _outputPrefix = "s3://some-other-bucket/out/";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Provider().SubmitAsync(Job(), CancellationToken.None));
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "PersonaStudio.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}

/// <summary>Implements an interface with only the methods a test needs; anything else throws.</summary>
public static class Fake
{
    public static T Create<T>(Dictionary<string, Func<object?[], object?>> handlers)
        where T : class
    {
        var proxy = DispatchProxy.Create<T, FakeProxy>();
        ((FakeProxy)(object)proxy).Handlers = handlers;
        return proxy;
    }
}

public class FakeProxy : DispatchProxy
{
    internal Dictionary<string, Func<object?[], object?>> Handlers { get; set; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        Handlers.TryGetValue(targetMethod!.Name, out var handler)
            ? handler(args ?? [])
            : throw new NotSupportedException($"{targetMethod.DeclaringType?.Name}.{targetMethod.Name} isn't faked.");
}
