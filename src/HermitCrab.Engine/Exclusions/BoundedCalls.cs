namespace HermitCrab.Engine.Exclusions;

/// <summary>
/// Calls into a search service that block for as long as it does, so they're made off this thread and given up on.
/// Once is enough: the next would hang too, and several folders' waits would add up to more than a setting's check gets.
/// </summary>
/// <param name="noAnswer">What <see cref="SearchUnavailableException"/> says when one is given up on.</param>
internal sealed class BoundedCalls(string noAnswer)
{
    private bool _hung;

    public async Task<T> RunAsync<T>(Func<T> call, TimeSpan timeout, CancellationToken ct)
    {
        if (_hung)
        {
            throw new SearchUnavailableException(noAnswer);
        }

        try
        {
            return await Task.Run(call, ct).WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            _hung = true;
            throw new SearchUnavailableException(noAnswer, ex);
        }
    }
}
