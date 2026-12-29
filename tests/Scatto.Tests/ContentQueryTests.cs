using Scatto.Core;

namespace Scatto.Tests;

[TestClass]
public class ContentQueryTests
{
    static void AssertTerms(string text, params ContentTerm[] expected) =>
        CollectionAssert.AreEqual(expected, ContentQuery.Parse(text).ToArray(), text);

    [TestMethod]
    public void WordsAndPhrasesAreSeparated()
    {
        AssertTerms("  fattura 2026 ", new("fattura", false), new("2026", false));
        AssertTerms("\"codice fiscale\" rossi", new("codice fiscale", true), new("rossi", false));
        AssertTerms("rossi\"codice fiscale\"", new("rossi", false), new("codice fiscale", true));
    }

    [TestMethod]
    public void UnclosedOrEmptyQuotesAreHarmless()
    {
        AssertTerms("\"codice fisc", new ContentTerm("codice fisc", true));
        AssertTerms("\"\" \"  \"");
        AssertTerms("");
    }
}
