using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

public enum RunningStyle
{
    Nige,
    Senko,
    Sashi,
    Oikomi,
}

public sealed class Entry
{
    public readonly int Number;
    public readonly string Name;
    public readonly RunningStyle Style;
    public readonly float Ability;
    public readonly float BestDistance;
    public readonly int Condition;
    public readonly float Weight;

    public Entry(int number, string name, RunningStyle style, float ability, float bestDistance, int condition,
        float weight)
    {
        Number = number;
        Name = name;
        Style = style;
        Ability = ability;
        BestDistance = bestDistance;
        Condition = condition;
        Weight = weight;
    }

    public string StyleName
    {
        get
        {
            switch (Style)
            {
                case RunningStyle.Nige: return "逃げ";
                case RunningStyle.Senko: return "先行";
                case RunningStyle.Sashi: return "差し";
                default: return "追込";
            }
        }
    }
}

public static class FieldFile
{
    const int k_MinHorses = 8;
    const int k_MaxHorses = 16;

    static readonly string[][] k_Columns =
    {
        new[] { "馬番", "number" },
        new[] { "馬名", "name" },
        new[] { "脚質", "style" },
        new[] { "能力", "ability" },
        new[] { "適性距離", "best_distance" },
        new[] { "調子", "condition" },
        new[] { "斤量", "weight" },
    };

    public static Entry[] Load(string path)
    {
        return Parse(File.ReadAllText(path, new UTF8Encoding(false)), path);
    }

    public static Entry[] Parse(string text, string source)
    {
        var lines = new List<KeyValuePair<int, string>>();
        var all = text.TrimStart('﻿').Split('\n');
        for (var i = 0; i < all.Length; i++)
        {
            var line = all[i].TrimEnd('\r');
            if (line.Trim().Length > 0) lines.Add(new KeyValuePair<int, string>(i + 1, line));
        }
        if (lines.Count == 0) throw new FormatException($"{source}: the file is empty");

        var header = Split(lines[0].Value);
        var at = new int[k_Columns.Length];
        for (var c = 0; c < k_Columns.Length; c++)
        {
            at[c] = IndexOfColumn(header, k_Columns[c]);
            if (at[c] < 0) throw new FormatException($"{source}: column {k_Columns[c][0]}|{k_Columns[c][1]} is missing");
        }

        var rows = lines.Count - 1;
        if (rows < k_MinHorses || rows > k_MaxHorses)
        {
            throw new FormatException($"{source}: {rows} horses, expected {k_MinHorses} to {k_MaxHorses}");
        }
        var entries = new Entry[rows];
        var seen = new bool[rows];
        for (var r = 0; r < rows; r++)
        {
            var row = lines[r + 1].Key;
            var cells = Split(lines[r + 1].Value);
            string Cell(int column)
            {
                return at[column] < cells.Count ? cells[at[column]].Trim() : "";
            }
            Exception Bad(int column, string why)
            {
                return new FormatException($"{source}: row {row} column {k_Columns[column][0]}: {why} '{Cell(column)}'");
            }

            if (!int.TryParse(Cell(0), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) throw Bad(0, "not a whole number");
            if (number < 1 || number > rows) throw Bad(0, $"outside 1..{rows}");
            if (seen[number - 1]) throw Bad(0, "used twice");
            seen[number - 1] = true;

            var name = Cell(1);
            if (name.Length == 0) throw Bad(1, "empty");
            if (!TryStyle(Cell(2), out var style)) throw Bad(2, "unknown style");
            if (!TryNumber(Cell(3), out var ability) || ability < 0f || ability > 100f) throw Bad(3, "not a number from 0 to 100");
            if (!TryNumber(Cell(4), out var best) || best <= 0f) throw Bad(4, "not a distance in metres");
            if (!TryCondition(Cell(5), out var condition)) throw Bad(5, "not -2..2 or ◎ ○ ― △ ×");
            if (!TryNumber(Cell(6), out var weight) || weight <= 0f) throw Bad(6, "not a weight in kilograms");
            entries[number - 1] = new Entry(number, name, style, ability, best, condition, weight);
        }
        return entries;
    }

    static int IndexOfColumn(List<string> header, string[] names)
    {
        for (var i = 0; i < header.Count; i++)
        {
            var title = header[i].Trim().TrimStart('﻿');
            foreach (var name in names)
            {
                if (string.Equals(title, name, StringComparison.OrdinalIgnoreCase)) return i;
            }
        }
        return -1;
    }

    static bool TryNumber(string cell, out float value)
    {
        return float.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    static bool TryStyle(string cell, out RunningStyle style)
    {
        switch (cell.Trim().ToLowerInvariant())
        {
            case "逃げ": case "nige": style = RunningStyle.Nige; return true;
            case "先行": case "senko": style = RunningStyle.Senko; return true;
            case "差し": case "sashi": style = RunningStyle.Sashi; return true;
            case "追込": case "追い込み": case "oikomi": style = RunningStyle.Oikomi; return true;
        }
        style = RunningStyle.Nige;
        return false;
    }

    static bool TryCondition(string cell, out int condition)
    {
        switch (cell)
        {
            case "◎": condition = 2; return true;
            case "○": condition = 1; return true;
            case "": case "―": case "-": condition = 0; return true;
            case "△": condition = -1; return true;
            case "×": condition = -2; return true;
        }
        return int.TryParse(cell, NumberStyles.Integer, CultureInfo.InvariantCulture, out condition)
            && condition >= -2 && condition <= 2;
    }

    static List<string> Split(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else cell.Append(c);
        }
        cells.Add(cell.ToString());
        return cells;
    }
}
