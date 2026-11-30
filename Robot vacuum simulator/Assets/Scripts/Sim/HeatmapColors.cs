using UnityEngine;

namespace RobotVacuum.Sim
{
    /// <summary>
    /// The one place per-cell numbers become colour. Works on plain values (dwell, cleanliness, target), so
    /// the live overlay, the exported PNGs and the analysis screen all colour a cell identically. Its defaults
    /// come from <see cref="HeatmapDefaults"/>.
    /// </summary>
    public static class HeatmapColors
    {
        const int PaletteSize = 256;
        const int ModeCount = 3;

        static readonly Color32[][] palettes = new Color32[ModeCount][];
        static readonly float[] paletteScalars = new float[ModeCount];

        /// <summary>What a mode measures: dwell for Coverage, cleanliness for the other two.</summary>
        public static float Value(HeatmapMode mode, float dwellSeconds, float cleanliness) =>
            mode == HeatmapMode.FloorCoverage ? dwellSeconds : cleanliness;

        /// <summary>The value at the top of a mode's colour range.</summary>
<<<<<<< Updated upstream
        public static float Range(HeatmapMode mode, float targetMaxClean) =>
            targetMaxClean * Scalar(mode);

        /// <summary>Where 1x target_max_clean sits along a mode's range, 0 to 1.</summary>
        public static float TargetPosition(HeatmapMode mode) =>
            Mathf.Min(1f, 1f / Mathf.Max(Scalar(mode), 1e-6f));
=======
        public static float Range(HeatmapMode mode, float targetMaxClean, float overCoverageTargetScalar = 0f) =>
            targetMaxClean * Scalar(mode, overCoverageTargetScalar);

        /// <summary>Where 1x target_max_clean sits along a mode's range, 0 to 1.</summary>
        public static float TargetPosition(HeatmapMode mode, float overCoverageTargetScalar = 0f) =>
            Mathf.Min(1f, 1f / Mathf.Max(Scalar(mode, overCoverageTargetScalar), 1e-6f));
>>>>>>> Stashed changes

        /// <summary>The top of a mode's range as a multiple of target_max_clean.</summary>
        static float Scalar(HeatmapMode mode, float overCoverageTargetScalar) =>
            mode == HeatmapMode.FloorCoverage
                ? HeatmapDefaults.DwellTargetScalar
                : Mathf.Max(1f, overCoverageTargetScalar > 0f
                    ? overCoverageTargetScalar
                    : HeatmapDefaults.OverCoverageTargetScalar);

        /// <summary>A cell's position along the mode's range, 0 to 1. Values past the top stay at 1.</summary>
        public static float Normalize(HeatmapMode mode, float dwellSeconds, float cleanliness, float targetMaxClean,
            float overCoverageTargetScalar = 0f)
        {
            float value = Value(mode, dwellSeconds, cleanliness);
            if (value <= 0f) return 0f;

            float range = Range(mode, targetMaxClean, overCoverageTargetScalar);
            return range > 0f ? Mathf.Clamp01(value / range) : 1f;
        }

        /// <summary>The colour for a cell. Fully clear when the mode's value is zero.</summary>
        public static Color32 Evaluate(HeatmapMode mode, float dwellSeconds, float cleanliness, float targetMaxClean,
            float overCoverageTargetScalar = 0f) =>
            Palette(mode, overCoverageTargetScalar)[PaletteIndex(
                Normalize(mode, dwellSeconds, cleanliness, targetMaxClean, overCoverageTargetScalar))];

        /// <summary>Index into <see cref="Palette"/> for a normalised position.</summary>
        public static int PaletteIndex(float normalized) =>
            Mathf.Clamp(Mathf.RoundToInt(normalized * (PaletteSize - 1)), 0, PaletteSize - 1);

        /// <summary>The mode's 256 colours, alpha included. Entry 0 is always fully clear.</summary>
        public static Color32[] Palette(HeatmapMode mode)
            => Palette(mode, 0f);

        /// <summary>The mode's 256 colours for the configured cleanliness range. Entry 0 is always fully clear.</summary>
        public static Color32[] Palette(HeatmapMode mode, float overCoverageTargetScalar)
        {
            int slot = Mathf.Clamp((int)mode, 0, ModeCount - 1);
            float scalar = Scalar((HeatmapMode)slot, overCoverageTargetScalar);
            if (palettes[slot] == null || !Mathf.Approximately(paletteScalars[slot], scalar))
            {
                palettes[slot] = BuildPalette((HeatmapMode)slot, scalar);
                paletteScalars[slot] = scalar;
            }
            return palettes[slot];
        }

        /// <summary>Throws away the cached palettes. For tests, or after editing the colours at run time.</summary>
        public static void Rebuild()
        {
            for (int i = 0; i < ModeCount; i++) palettes[i] = null;
        }

        static Color32[] BuildPalette(HeatmapMode mode, float scalar)
        {
            var palette = new Color32[PaletteSize];
<<<<<<< Updated upstream
=======
            float targetAt = TargetPosition(mode, scalar);
            int targetIndex = PaletteIndex(targetAt);
>>>>>>> Stashed changes

            for (int i = 0; i < PaletteSize; i++)
            {
                float t = i / (float)(PaletteSize - 1);
<<<<<<< Updated upstream
                palette[i] = ColorAt(mode, t);
=======

                Color color;
                if (i <= targetIndex)
                    color = Sample(HeatmapDefaults.CoolSpectrum, targetIndex > 0 ? i / (float)targetIndex : 1f);
                else
                    color = Sample(HeatmapDefaults.WarmSpectrum, (i - targetIndex) / (float)(PaletteSize - 1 - targetIndex));

                float alphaT = HeatmapDefaults.OpacityPlateausAtTarget && targetAt > 0f ? Mathf.Min(t, targetAt) / targetAt : t;
                color.a = Mathf.Lerp(HeatmapDefaults.AlphaLow, HeatmapDefaults.AlphaHigh, alphaT);
                palette[i] = color;
>>>>>>> Stashed changes
            }

            // Nothing there yet stays see-through, so the real floor shows from the start.
            palette[0] = default;
            return palette;
        }

        static Color32 ColorAt(HeatmapMode mode, float t)
        {
            if (t <= 0f) return default;

            float targetAt = TargetPosition(mode);
            Color color;
            if (mode == HeatmapMode.FloorCleanliness)
                color = Sample(HeatmapDefaults.SingleSpectrum, t);
            else if (t <= targetAt)
                color = Sample(HeatmapDefaults.CoolSpectrum, targetAt > 0f ? t / targetAt : 1f);
            else
            {
                float warmT = (t - targetAt) / (1f - targetAt);
                if (mode == HeatmapMode.FloorOverCoverage && HeatmapDefaults.OverCoverageTargetScalar > 1f)
                {
                    // Log scaling gives useful colour changes to values near the target even when the
                    // fixed endpoint is deliberately beyond anything a run is likely to reach.
                    float endpoint = HeatmapDefaults.OverCoverageTargetScalar;
                    warmT = Mathf.Log(1f + warmT * (endpoint - 1f)) / Mathf.Log(endpoint);
                }
                color = Sample(HeatmapDefaults.WarmSpectrum, warmT);
            }

            float alphaT = HeatmapDefaults.OpacityPlateausAtTarget && targetAt > 0f
                ? Mathf.Min(t, targetAt) / targetAt
                : t;
            color.a = Mathf.Lerp(HeatmapDefaults.AlphaLow, HeatmapDefaults.AlphaHigh, alphaT);
            return color;
        }

        // Linear blend along evenly spaced colour stops; t is 0 to 1.
        static Color Sample(Color[] stops, float t)
        {
            if (stops == null || stops.Length == 0) return Color.white;
            if (stops.Length == 1) return stops[0];

            float scaled = Mathf.Clamp01(t) * (stops.Length - 1);
            int low = Mathf.Min((int)scaled, stops.Length - 2);
            return Color.Lerp(stops[low], stops[low + 1], scaled - low);
        }
    }
}
