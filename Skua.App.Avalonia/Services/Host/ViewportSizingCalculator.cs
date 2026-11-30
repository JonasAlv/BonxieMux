using System;

namespace Skua.App.Avalonia.Services.Host;

/// <summary>
/// Pure viewport sizing and grid tile geometry calculator shared by docked and detached host shells.
/// </summary>
internal static class ViewportSizingCalculator
{
    public const double NativeGameAspect = 960.0 / 550.0;

    public static (double Left, double Top, double Width, double Height) ComputeFitRect(double containerW, double containerH)
    {
        double targetW;
        double targetH;
        if (containerW / containerH > NativeGameAspect)
        {
            targetH = containerH;
            targetW = Math.Max(1.0, Math.Round(containerH * NativeGameAspect));
        }
        else
        {
            targetW = containerW;
            targetH = Math.Max(1.0, Math.Round(containerW / NativeGameAspect));
        }

        double left = Math.Max(0.0, (containerW - targetW) / 2.0);
        double top = Math.Max(0.0, (containerH - targetH) / 2.0);
        return (left, top, targetW, targetH);
    }

    public static string NormalizeGridLayout(string? value) =>
        value is "vertical" or "horizontal" ? value : "auto";

    public static (int Cols, int Rows) ComputeGridShape(string layout, int count)
    {
        return layout switch
        {
            "vertical" => (1, Math.Max(count, 1)),
            "horizontal" => (Math.Max(count, 1), 1),
            _ => (
                (int)Math.Ceiling(Math.Sqrt(count)),
                (int)Math.Ceiling((double)count / (int)Math.Ceiling(Math.Sqrt(count)))
            )
        };
    }

    public static (int X, int Y, int W, int H) ComputeGridTileRect(int index, int count, int cols, int rows, int areaW, int areaH)
    {
        int row = index / cols;
        int col = index % cols;
        int inRow = row == rows - 1 ? count - row * cols : cols;
        int cellW = areaW / cols;
        int cellH = areaH / rows;
        int rowShift = (cols - inRow) * cellW / 2;
        int tileW = cellW;
        int tileH = tileW * 550 / 960;
        if (tileH > cellH)
        {
            tileH = cellH;
            tileW = tileH * 960 / 550;
        }

        return (
            col * cellW + rowShift + (cellW - tileW) / 2,
            row * cellH + (cellH - tileH) / 2,
            Math.Max(tileW, 1),
            Math.Max(tileH, 1));
    }
}
