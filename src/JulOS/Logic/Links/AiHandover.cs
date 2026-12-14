namespace JulOS.Links;

/// <summary>The pure rule of the key the AI app hands over (decision 113): what a key may look like before JulOS seals it.</summary>
public static class AiHandover
{
    public const int MinKey = 20, MaxKey = 200;

    /// <summary>A key is 20 to 200 printable characters (ASCII from "!" to "~": no space, no control character, nothing that cannot travel in a header).</summary>
    public static bool KeyOk(string? key) => key is { Length: >= MinKey and <= MaxKey } && key.All(c => c is >= '!' and <= '~');
}
