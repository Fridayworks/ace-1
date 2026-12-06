using Ace.Core.Parsing;

namespace Ace.Core.Extraction;

/// <summary>
/// Stage 3 of the extraction pipeline (REQ-DC002-10, -15, ADR-009 D1).
/// Deliberately <i>derived</i> from the shipped language seam rather than re-invented:
/// <see cref="IAnalyzer"/> already is
/// <c>{ Language, Version, CanHandle(path), AnalyzeAsync(path, content, ct) }</c>
/// (<c>Parsing/IAnalyzer.cs:8-27</c>, design §2.2 / §2.6 "IAnalyzer member set — frozen").
/// </summary>
/// <remarks>
/// A second language extractor is therefore added by implementing this interface, never by widening
/// the stage-3 contract. Implementations stay resilient to malformed input: parse problems come back as
/// <see cref="FileAnalysis.Diagnostics"/>, not as exceptions (SRS §17, ADR-012 D8).
/// </remarks>
public interface ISymbolExtractor : IAnalyzer
{
}
