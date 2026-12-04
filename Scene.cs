namespace ShellyDesk;

internal sealed record SceneStep(string Transport, string DeviceKey, string DeviceName, string Kind, int ChannelId, string Action,
    int? Value = null);

internal sealed record SavedScene(string Name, SceneStep[] Steps);

internal sealed record SceneExecution(int Confirmed, Exception? Failure)
{
    public static async Task<SceneExecution> SendAsync(IEnumerable<Func<CancellationToken, Task>> commands, CancellationToken token)
    {
        var confirmed = 0;
        try
        {
            foreach (var send in commands)
            {
                token.ThrowIfCancellationRequested();
                await send(token);
                confirmed++;
            }
            return new(confirmed, null);
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            return new(confirmed, ex);
        }
    }
}
