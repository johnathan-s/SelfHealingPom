namespace SelfHealingPom.Core;

public static class HealingPromptFiles
{
    public static string Load(Configuration.HealingOptions options)
    {
        var agent = StripFrontMatter(ReadRequired(options.AgentPromptPath, "agent prompt"));
        var skills = StripFrontMatter(ReadRequired(options.SkillsPromptPath, "skills prompt"));
        return agent.TrimEnd() + Environment.NewLine + Environment.NewLine + "Skills:" + Environment.NewLine + skills.Trim();
    }

    internal static string StripFrontMatter(string markdown)
    {
        if (!markdown.StartsWith("---", StringComparison.Ordinal))
            return markdown;

        var firstLineEnd = markdown.IndexOf('\n');
        if (firstLineEnd < 0)
            return markdown;

        var closing = markdown.IndexOf("\n---", firstLineEnd + 1, StringComparison.Ordinal);
        if (closing < 0)
            return markdown;

        return markdown[(closing + 4)..].TrimStart();
    }

    private static string ReadRequired(string configuredPath, string description)
    {
        var path = ResolvePath(configuredPath);
        if (!File.Exists(path))
            throw new FileNotFoundException($"The {description} file was not found.", path);

        return File.ReadAllText(path);
    }

    private static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
            return path;

        var relativeToOutput = Path.Combine(AppContext.BaseDirectory, path);
        if (File.Exists(relativeToOutput))
            return relativeToOutput;

        return Path.GetFullPath(path);
    }
}
