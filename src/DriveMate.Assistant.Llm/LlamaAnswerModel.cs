using System.Text;
using LLama;
using LLama.Common;
using LLama.Exceptions;
using LLama.Sampling;
using LLama.Transformers;

namespace DriveMate.Assistant.Llm;

/// <summary>
/// Runs a GGUF model file on this PC through llama.cpp. Nothing here uses the network: the model
/// is a file on disk, and the whole answer is worked out by this PC's own processor.
/// </summary>
public sealed class LlamaAnswerModel : IAnswerModel, IDisposable
{
    // Room for the instructions, the manual extracts and the answer, counted in tokens (word pieces).
    private const uint ContextTokens = 4096;
    private const int LongestAnswerTokens = 200;

    private readonly LLamaWeights _weights;
    private readonly ModelParams _parameters;
    private readonly Func<string, string, string>? _promptLayout;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    private LlamaAnswerModel(LLamaWeights weights, ModelParams parameters, Func<string, string, string>? promptLayout)
    {
        _weights = weights;
        _parameters = parameters;
        _promptLayout = promptLayout;
    }

    /// <param name="promptLayout">
    /// Builds the prompt from the instructions and question, for a model whose layout the library
    /// doesn't know. Null uses the layout named in the model file.
    /// </param>
    /// <exception cref="ModelFailedException">The file couldn't be loaded.</exception>
    public static async Task<LlamaAnswerModel> LoadAsync(
        string path,
        CancellationToken cancellationToken,
        Func<string, string, string>? promptLayout = null)
    {
        try
        {
            // Even creating these settings calls the native library, so it can fail here too.
            var parameters = new ModelParams(path)
            {
                ContextSize = ContextTokens,
            };

            LLamaWeights weights = await LLamaWeights.LoadFromFileAsync(parameters, cancellationToken).ConfigureAwait(false);
            return new LlamaAnswerModel(weights, parameters, promptLayout);
        }
        catch (Exception ex) when (IsLibraryFailure(ex))
        {
            throw new ModelFailedException($"could not load {Path.GetFileName(path)}, or the AI library couldn't start on this PC", ex);
        }
    }

    public async Task<string> CompleteAsync(string instructions, string question, CancellationToken cancellationToken)
    {
        var inference = new InferenceParams
        {
            MaxTokens = LongestAnswerTokens,

            // Always pick the likeliest next word, so the same question gets the same answer.
            SamplingPipeline = new GreedySamplingPipeline(),
        };

        // Stop can leave an earlier question still finishing, and one at a time is all this PC can do well.
        await _oneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string prompt = _promptLayout?.Invoke(instructions, question) ?? LayOutFromModelFile(instructions, question);

            // A stateless executor starts fresh each time, so one question can't affect the next.
            var executor = new StatelessExecutor(_weights, _parameters);
            var reply = new StringBuilder();
            await foreach (string piece in executor.InferAsync(prompt, inference, cancellationToken).ConfigureAwait(false))
            {
                reply.Append(piece);
            }

            // The library can simply stop early when cancelled, and half an answer mustn't look like an answer.
            cancellationToken.ThrowIfCancellationRequested();
            return reply.ToString();
        }
        catch (Exception ex) when (IsLibraryFailure(ex))
        {
            throw new ModelFailedException(ex.Message, ex);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public void Dispose() => _weights.Dispose();

    // What a missing or unusable native library looks like. The search must keep working if this happens.
    private static bool IsLibraryFailure(Exception ex) =>
        ex is RuntimeError or TypeInitializationException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException;

    // Each model expects its conversation laid out in its own way. The model file names the layout.
    private string LayOutFromModelFile(string instructions, string question)
    {
        var template = new LLamaTemplate(_weights) { AddAssistant = true };
        template.Add("system", instructions);
        template.Add("user", question);
        return PromptTemplateTransformer.ToModelPrompt(template);
    }
}
