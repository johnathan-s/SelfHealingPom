using Microsoft.Extensions.Logging;
using SelfHealingPom.Configuration;

namespace SelfHealingPom.Core;

/// <summary>Everything a page object needs. Options are read through a delegate so config edits apply to later tests.</summary>
public sealed record PomContext(
    PomFileStore Store,
    IElementHealer Healer,
    Func<FrameworkOptions> GetOptions,
    ILogger Logger);
