namespace LevelForgeDemo
{
    /// <summary>Hard caps and advisory thresholds for editor generation and blueprint imports.</summary>
    internal static class LevelForgeGenerationLimits
    {
        internal const int MaxDimension = 250;
        internal const int MaxPaintLayer = 16;
        internal const int MaxBuildObjects = 10000; // estimate includes floor and 2*(width+depth) perimeter pieces
        internal const int WarnBuildObjects = 2000;
        internal const int MaxEstimatedSceneObjects = 30000;
        internal const int WarnEstimatedSceneObjects = 6000;
        internal const int MaxBlueprintPieces = 12000; // editable scenes may accumulate extra props
        internal const float MaxCellSize = 250f;
    }
}
