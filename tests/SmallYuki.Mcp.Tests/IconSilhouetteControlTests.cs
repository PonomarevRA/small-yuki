namespace SmallYuki.Mcp.Tests;

public sealed class IconSilhouetteControlTests
{
    private const string GearLikeSvg = """
        <svg viewBox="0 0 64 64" xmlns="http://www.w3.org/2000/svg">
          <circle cx="32" cy="32" r="12" fill="#24324a"/>
          <path d="M32 8 L34 18 L30 18 Z M32 56 L34 46 L30 46 Z" fill="#24324a"/>
        </svg>
        """;

    [Theory]
    [InlineData("<svg viewBox=\"0 0 64 64\"><circle cx=\"32\" cy=\"32\" r=\"18\" fill=\"#24324a\"/></svg>", true)]
    [InlineData("<svg viewBox=\"0 0 64 64\"><rect x=\"16\" y=\"16\" width=\"32\" height=\"32\" fill=\"#24324a\"/></svg>", true)]
    [InlineData(GearLikeSvg, false)]
    public void Geometry_guard_flags_generic_placeholders(string svg, bool expectedGeneric)
    {
        Assert.Equal(expectedGeneric, IconSvgGeometryGuard.IsLikelyGenericPlaceholder(svg, out _));
    }

    [Fact]
    public void Review_parser_reads_recognizable_score_and_fix()
    {
        const string source = """
            RECOGNIZABLE: yes
            SCORE: 85
            MISSING:
            - none
            FIX: keep the teeth larger
            """;
        Assert.True(IconSilhouetteReviewer.TryParse(source, out var review));
        Assert.True(review.Recognizable);
        Assert.Equal(85, review.Score);
        Assert.True(review.PassesStrictControl);
        Assert.Equal("keep the teeth larger", review.FixHint);
    }

    [Fact]
    public void Strict_control_rejects_missing_feature_or_malformed_review()
    {
        Assert.True(IconSilhouetteReviewer.TryParse("RECOGNIZABLE: yes\nSCORE: 90\nMISSING:\n- center hole\nFIX: add it", out var missing));
        Assert.False(missing.PassesStrictControl);
        Assert.False(IconSilhouetteReviewer.TryParse("SCORE: 90\nFIX: incomplete", out _));
    }
}
