using System.Collections.Generic;
using System.Threading.Tasks;

namespace QuickLook.Plugin.WavLabelViewer;

internal static class FastCopy
{
    public static double[,] ConvertToDouble2DArrayParallel(this IList<float[]> source)
    {
        if (source == null || source.Count == 0)
            return new double[0, 0];

        int rows = source.Count;
        int cols = source[0].Length;
        double[,] result = new double[cols, rows];

        Parallel.For(0, rows, i => {
            for (int j = 0; j < cols; j++)
            {
                result[(cols - 1) - j, i] = source[i][j];
            }
        });

        return result;
    }
}
