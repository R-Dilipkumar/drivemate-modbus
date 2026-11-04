namespace DriveMate.Assistant.Llm;

/// <summary>Loads the helper's AI model from a file on this PC, once, the first time it's needed.</summary>
public sealed class LocalModelSource : IAnswerModelSource
{
    private readonly string _modelPath;
    private readonly SemaphoreSlim _loadOneAtATime = new(1, 1);
    private LlamaAnswerModel? _model;

    public LocalModelSource(string modelPath)
    {
        _modelPath = modelPath;
    }

    public string Description => File.Exists(_modelPath)
        ? $"Runs on this PC with no internet, using {Path.GetFileName(_modelPath)}. AI answers can be wrong, so check the pages shown."
        : $"No AI model is installed, so this shows parts of the manual only. See the README to add one. It goes here: {_modelPath}";

    public async Task<IAnswerModel?> GetModelAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_modelPath))
        {
            return null;
        }

        await _loadOneAtATime.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _model ??= await LlamaAnswerModel.LoadAsync(_modelPath, cancellationToken).ConfigureAwait(false);
            return _model;
        }
        finally
        {
            _loadOneAtATime.Release();
        }
    }
}
