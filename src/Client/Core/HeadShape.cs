using System;
using System.Numerics;

namespace RestrictionRemover.Client.Core;

/// <summary>How far the skin reaches in every direction, typical of the game's player heads.</summary>
internal static class HeadShape
{
    private const int Size = 32;

    // Millimetres on a 32 x 32 grid, laid out like DirectionMap.
    private const string Data =
        "a2lpaGlrcoKy5fBkZGRkZGRkZGRk8OWygnJraWhpaWpqaWhoaW13jenpZGRkZGTn52RkZGRk6euOdm1paGhpamppaGhpbnqV9fZkZGRk4/z742RkZGT19ZR5" +
        "bmloaGlpaWhoZ2lvev/7uWTQ2en9///96djOZLP+/3luaWdnaGlpZ2dmaG13/9rU4unv+Pmiofn37+jh0tr/dWtnZmZnaGhmZWRlanHx4+Po6u6YnKKhm5ft" +
        "6ebj4/BvaGRjZWZnZ2VjYmJma3J4fYKHj5mkqKijmI6GgHl1cGlkYWFjZGZkY2FfX2FlaW1zfIWQnaeoqKabj4V7cmtnZGBeXmBiZGJgXWJkZWdmanJ8hY+c" +
        "o6OiopuOhXxxaGVmZGNhXF9hX15hY2NjZGRncXiBio6RkpKQjImAeG9mY2RjY2JgXF5cX2BhYF9fXmRtdHyDhYmNjYeEgnpzbWRdXl9fYF9fXFxfXl5ZWllc" +
        "Y2pwdnl6ho2NhXh4dG9pY1xYWFddXl5cXF1ZWFhWWF1jam5wcnCCiIh/cHFwbWhhXFdVVldZXFxbWldXVFVYXmJoa2xraHN6eXBnamtqZmFcWFRTVldZWllX" +
        "VlJSVVldYWZpa2psbnFwbWtra2hlYFtXVFFRVVdYVFJRUVNWWV5laW1vcHFwb29vcHBvbWhjXFhVUVBQUVRSUVFRU1VZXmVpbXBxcXBvb3BwcXBtaGNcV1RR" +
        "UFBQUVRSUlJTVFdbYWdrbm9vb25ub29vbmtlX1pVU1FRUlJTWFRUVFRVV1peZGhsbW1ubW1tbm1rZ2JdWVZUU1NTU1ZYVlVWVldZW15iZ2ttbW1sbG1tbGpm" +
        "YVxZWFZWVVVVV1lZWFhZWVpcX2Nna25vbm5ubm5tamZhXVtZWVhXV1hYXFxbW1tcXV5gY2dsbnBwcHBwb21rZmJfXVxbWlpaW1xgX19eXl9fYGJkZ2tub3Fx" +
        "cHBvbWpmY2FfX15dXV1eX2JiY2JjY2NjZGRmaW1vcHFxcG5saWZjY2JiYWFhYWFiZWZmZmdnZ2ZmZmdoa21wcXFwbWtoZmVlZmZmZmVlZWRnaGlqa2xramlo" +
        "aGhqbG5vb25saWhnaGlqa2tqaWhnZmlqa2xub29vbWtqaWprbW5ubGtpaWlrbW5ubm1ramloamtsbnBxcnFwb21ra2trbW1ramprbW5wcXFwb21ramlqa21v" +
        "cHJzc3Nxb25sbGxsbGtsbG5vcXJycnFwbmxramtsbW9xcnR0dHNycG5tbGxsbG1ucHFyc3RzcnBvbWxqamxtb3Byc3R0dHNycG9tbW1tb3Byc3R0dHNycG9t" +
        "bGprbG1vcHJzdHR1dHNycG9ubm9wcXN0dHR0c3Fwb21saw==";

    private static readonly DirectionMap Map = Load();

    public static float Radius(Vector3 direction) => Map.Sample(direction);

    private static DirectionMap Load()
    {
        var data = Convert.FromBase64String(Data);
        var map = new DirectionMap();
        for (var i = 0; i < DirectionMap.Count; i++)
        {
            var x = Math.Clamp(((i % DirectionMap.Size) + 0.5f) * Size / DirectionMap.Size - 0.5f, 0f, Size - 1.001f);
            var y = Math.Clamp(((i / DirectionMap.Size) + 0.5f) * Size / DirectionMap.Size - 0.5f, 0f, Size - 1.001f);
            var (column, row) = ((int)x, (int)y);
            var (fx, fy) = (x - column, y - row);
            float At(int c, int r) => data[(r * Size) + c];
            var top = (At(column, row) * (1 - fx)) + (At(column + 1, row) * fx);
            var bottom = (At(column, row + 1) * (1 - fx)) + (At(column + 1, row + 1) * fx);
            map.Values[i] = ((top * (1 - fy)) + (bottom * fy)) / 1000f;
        }

        return map;
    }
}
