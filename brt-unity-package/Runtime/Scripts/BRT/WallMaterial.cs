using System;
using System.Linq;

namespace BRT
{
    /// <summary>
    /// A surface material: its absorption coefficient in each of a room's bands
    /// (see Room.BandFrequencies), from 0 (reflects all) to 1 (absorbs all).
    /// </summary>
    public sealed class WallMaterial
    {
        public string Name { get; }
        public string Description { get; }

        private readonly float[] absorption;

        /// <summary>A copy of the coefficients, one per band.</summary>
        public float[] Absorption => (float[])absorption.Clone();

        /// <summary>
        /// From coefficients for the octave bands 125 Hz to 4 kHz, as published tables give them.
        /// 62.5 Hz takes the 125 Hz value, and 8 and 16 kHz the 4 kHz value.
        /// </summary>
        private WallMaterial(string name, string description, float a125, float a250, float a500, float a1k, float a2k, float a4k)
        {
            Name = name;
            Description = description;
            absorption = new[] { a125, a125, a250, a500, a1k, a2k, a4k, a4k, a4k };
        }

        /// <summary>
        /// Common materials, with typical coefficients from published absorption tables. Real
        /// surfaces vary with thickness, mounting and finish, so treat them as a starting point.
        /// </summary>
        public static readonly WallMaterial[] All =
        {
            new WallMaterial("Concrete", "Poured or sealed concrete.", 0.01f, 0.01f, 0.02f, 0.02f, 0.02f, 0.02f),
            new WallMaterial("Painted concrete block", "Concrete blocks, painted.", 0.10f, 0.05f, 0.06f, 0.07f, 0.09f, 0.08f),
            new WallMaterial("Brick", "Unglazed brick.", 0.03f, 0.03f, 0.03f, 0.04f, 0.05f, 0.07f),
            new WallMaterial("Plaster", "Plaster on brick or concrete.", 0.01f, 0.02f, 0.02f, 0.03f, 0.04f, 0.05f),
            new WallMaterial("Plasterboard", "Gypsum board on studs.", 0.29f, 0.10f, 0.05f, 0.04f, 0.07f, 0.09f),
            new WallMaterial("Glass", "Ordinary window glass.", 0.35f, 0.25f, 0.18f, 0.12f, 0.07f, 0.04f),
            new WallMaterial("Tile or marble", "Glazed tile or marble.", 0.01f, 0.01f, 0.01f, 0.01f, 0.02f, 0.02f),
            new WallMaterial("Wood panelling", "Plywood panels on battens.", 0.28f, 0.22f, 0.17f, 0.09f, 0.10f, 0.11f),
            new WallMaterial("Wood floor", "Wooden floor on joists.", 0.15f, 0.11f, 0.10f, 0.07f, 0.06f, 0.07f),
            new WallMaterial("Vinyl floor", "Linoleum or vinyl on concrete.", 0.02f, 0.03f, 0.03f, 0.03f, 0.03f, 0.02f),
            new WallMaterial("Carpet on concrete", "Heavy carpet laid directly on concrete.", 0.02f, 0.06f, 0.14f, 0.37f, 0.60f, 0.65f),
            new WallMaterial("Carpet on underlay", "Heavy carpet on foam or felt underlay.", 0.08f, 0.24f, 0.57f, 0.69f, 0.71f, 0.73f),
            new WallMaterial("Heavy curtains", "Heavy fabric draped in folds.", 0.14f, 0.35f, 0.55f, 0.72f, 0.70f, 0.65f),
            new WallMaterial("Acoustic ceiling tiles", "Suspended mineral-fibre tiles.", 0.70f, 0.66f, 0.72f, 0.92f, 0.88f, 0.75f),
            new WallMaterial("Open", "Absorbs everything, like an open window or the open sky.", 1f, 1f, 1f, 1f, 1f, 1f),
        };

        /// <summary>The material with this name, ignoring case, or null.</summary>
        public static WallMaterial Find(string name) =>
            string.IsNullOrEmpty(name) ? null : All.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Whether these coefficients are this material's.</summary>
        public bool Matches(float[] coefficients) =>
            coefficients != null && coefficients.Length == absorption.Length &&
            coefficients.Zip(absorption, (a, b) => Math.Abs(a - b) < 1e-4f).All(x => x);
    }
}
