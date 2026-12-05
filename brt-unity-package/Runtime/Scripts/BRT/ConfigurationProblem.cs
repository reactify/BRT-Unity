namespace BRT
{
    public enum ProblemSeverity
    {
        /// <summary>Part of the configuration is ignored or silent.</summary>
        Error,
        /// <summary>It's built, but probably doesn't sound as intended.</summary>
        Warning,
    }

    /// <summary>
    /// A problem found by BRTSystem.Validate. Names the listener, path, environment or room it
    /// concerns, where it concerns one; the others are null.
    /// </summary>
    public struct ConfigurationProblem
    {
        public ProblemSeverity severity;
        public string message;

        public string listener;
        public string path;
        public string environment;
        public string room;

        public override string ToString() => message;
    }
}
