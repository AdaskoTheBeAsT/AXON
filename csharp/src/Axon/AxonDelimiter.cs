namespace Axon;

/// <summary>
/// Field delimiter used in AXON data rows.
/// </summary>
public enum AxonDelimiter
{
    /// <summary>
    /// Pipe delimiter (<c>|</c>), the default AXON delimiter.
    /// </summary>
    Pipe = '|',

    /// <summary>
    /// Comma delimiter (<c>,</c>), optimal for BPE token merging on tabular payloads.
    /// </summary>
    Comma = ',',

    /// <summary>
    /// Tab delimiter (<c>\t</c>).
    /// </summary>
    Tab = '\t',
}
