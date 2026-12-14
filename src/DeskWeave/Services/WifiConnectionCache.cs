namespace DeskWeave.Services;

internal sealed class WifiConnectionCache(Func<string, string> read)
{
    private string? _interfaceId;
    private long _version;
    private string _reading = string.Empty;

    internal string Get(string interfaceId, string interfaceName, long version)
    {
        if (_interfaceId != interfaceId || _version != version)
        {
            _reading = read(interfaceName);
            _interfaceId = interfaceId;
            _version = version;
        }

        return _reading;
    }

    internal void Clear() => _interfaceId = null;
}
