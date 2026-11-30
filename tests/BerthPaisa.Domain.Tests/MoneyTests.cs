// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using BerthPaisa.Domain.Money;

namespace BerthPaisa.Domain.Tests;

public class MoneyTests
{
    [Theory]
    [InlineData("0.005", "0.01")]
    [InlineData("-0.005", "-0.01")]
    [InlineData("2.345", "2.35")]
    [InlineData("2.344999", "2.34")]
    [InlineData("1.125", "1.13")]   // half away from zero, not banker's (which would give 1.12)
    public void Rounds_half_away_from_zero(string input, string expected) =>
        Assert.Equal(decimal.Parse(expected), MoneyMath.Round(decimal.Parse(input)));

    [Fact]
    public void Decimal_arithmetic_has_no_binary_float_drift()
    {
        decimal total = 0;
        for (var i = 0; i < 1000; i++) total += 0.10m;
        Assert.Equal(100.00m, total);
        Assert.Equal(0.3m, 0.1m + 0.2m);
    }

    [Theory]
    [InlineData("12.34", 1234)]
    [InlineData("-0.01", -1)]
    [InlineData("1000000.99", 100000099)]
    public void Minor_unit_round_trip(string amount, long minor)
    {
        Assert.Equal(minor, MoneyMath.ToMinor(decimal.Parse(amount)));
        Assert.Equal(decimal.Parse(amount), MoneyMath.FromMinor(minor));
    }

    [Fact]
    public void Minor_units_for_zero_digit_currency()
    {
        Assert.Equal(1235, MoneyMath.ToMinor(1234.5m, 0));
        Assert.Equal(1234m, MoneyMath.FromMinor(1234, 0));
    }

    [Theory]
    [InlineData("100.00", 3, new[] { "33.34", "33.33", "33.33" })]
    [InlineData("-100.00", 3, new[] { "-33.34", "-33.33", "-33.33" })]
    [InlineData("0.05", 2, new[] { "0.03", "0.02" })]
    public void Allocation_sums_exactly(string amount, int parts, string[] expected)
    {
        var result = MoneyMath.Allocate(decimal.Parse(amount), parts);
        Assert.Equal(expected.Select(decimal.Parse), result);
        Assert.Equal(decimal.Parse(amount), result.Sum());
    }

    [Fact]
    public void Weighted_allocation_sums_exactly_and_is_deterministic()
    {
        var r = MoneyMath.AllocateByWeights(100m, [1m, 1m, 1m]);
        Assert.Equal(100m, r.Sum());
        Assert.Equal([33.34m, 33.33m, 33.33m], r);
        var r2 = MoneyMath.AllocateByWeights(-10m, [2m, 1m]);
        Assert.Equal(-10m, r2.Sum());
        Assert.Equal([-6.67m, -3.33m], r2);
    }

    [Theory]
    [InlineData("$1,234.50", "1234.50")]
    [InlineData("(12.00)", "-12.00")]
    [InlineData("-7", "-7")]
    [InlineData("  42.1 ", "42.1")]
    [InlineData("−3.25", "-3.25")]
    public void Parses_user_amounts(string text, string expected) => Assert.Equal(decimal.Parse(expected), MoneyMath.ParseUserAmount(text));

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("1e5")]
    [InlineData("99999999999999")]
    public void Rejects_invalid_amounts(string text) => Assert.Null(MoneyMath.ParseUserAmount(text));

    [Fact]
    public void Formats_with_true_minus_sign()
    {
        Assert.Equal("$1,234.50", MoneyMath.Format(1234.5m));
        Assert.Equal("−$12.00", MoneyMath.Format(-12m));
        Assert.Equal("+$5.00", MoneyMath.Format(5m, showPlus: true));
        Assert.Equal("$1,235", MoneyMath.Format(1234.5m, whole: true));
    }

    [Fact]
    public void Fx_conversion_preserves_original_and_rounds_reporting_amount()
    {
        var fx = new FxConversion(100m, "EUR", 1.08345m, new DateOnly(2026, 1, 2), "USD");
        Assert.Equal(108.35m, fx.ReportingAmount);
        Assert.Equal(100m, fx.OriginalAmount);
        Assert.Equal("EUR", fx.OriginalCurrency);
    }
}
