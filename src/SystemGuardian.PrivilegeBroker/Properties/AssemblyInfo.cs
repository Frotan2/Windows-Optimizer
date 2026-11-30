using System.Runtime.CompilerServices;

// Security-boundary tests drive the broker's internal validation pipeline
// directly (request signature, replay, reversibility honesty, risk floor).
[assembly: InternalsVisibleTo("SystemGuardian.Windows.Tests")]
