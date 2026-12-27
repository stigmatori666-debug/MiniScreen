using System.Collections.Generic;

namespace MiniScreen.Core;

/// <summary>Сцена: в какие часы и при какой программе какие темы листать и какую ставить яркость.</summary>
public sealed class Scene
{
    public string Name { get; set; } = "Сцена";
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string App { get; set; } = "";

    /// <summary>Темы сцены; пусто — темы не меняем.</summary>
    public List<string> Themes { get; set; } = new();

    /// <summary>Яркость 0..100 (0 — подсветка выключена); -1 — не менять.</summary>
    public int Brightness { get; set; } = -1;
}
