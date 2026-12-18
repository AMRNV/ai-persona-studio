using PersonaStudio.Application.Abstractions;
using PersonaStudio.Safety.Content;

namespace PersonaStudio.Application.Generation;

/// <summary>
/// Safety layer 2 (PRD §9.1): asks the classifier model about the prompt's meaning. Any failure (timeout,
/// HTTP error, unparseable answer) blocks: the check is fail-closed.
/// </summary>
public sealed class SemanticPromptClassifier(IChatModelProvider chat)
{
    public async Task<SemanticVerdict> ReviewAsync(string positivePrompt, CancellationToken cancellationToken)
    {
        string? raw;
        try
        {
            raw = await chat.CompleteAsync(
                ChatModelRole.SafetyClassifier,
                [new ChatTurn("system", SemanticPromptReview.SystemPrompt), new ChatTurn("user", positivePrompt)],
                cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException && !cancellationToken.IsCancellationRequested)
        {
            raw = null;
        }

        return SemanticPromptReview.Interpret(raw);
    }
}
