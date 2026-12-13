namespace JustyBase.DriverIpc.Tests;

public sealed class DriverValueCodecTests
{
    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    [InlineData("zażółć gęślą jaźń")]
    public void StringRoundTrips(string value)
    {
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));
    }

    [Fact]
    public void NullRoundTrips()
    {
        Assert.Null(DriverValueCodec.Decode(DriverValueCodec.Encode(null)));
        Assert.Null(DriverValueCodec.Decode(DriverValueCodec.Encode(DBNull.Value)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BoolRoundTrips(bool value) =>
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));

    [Theory]
    [InlineData(0L)]
    [InlineData(-42L)]
    [InlineData(long.MaxValue)]
    [InlineData(long.MinValue)]
    public void Int64RoundTrips(long value) =>
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));

    [Fact]
    public void UInt64AboveInt64MaxRoundTrips()
    {
        var value = (ulong)long.MaxValue + 5;
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(-0.25)]
    [InlineData(1e300)]
    public void DoubleRoundTrips(double value) =>
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));

    [Fact]
    public void DecimalPreservesScale()
    {
        var decoded = (decimal)DriverValueCodec.Decode(DriverValueCodec.Encode(123.4500m))!;
        Assert.Equal(123.4500m, decoded);
        Assert.Equal("123.4500", decoded.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void BytesRoundTrip()
    {
        var bytes = new byte[] { 0, 1, 2, 250, 255 };
        Assert.Equal(bytes, DriverValueCodec.Decode(DriverValueCodec.Encode(bytes)));
    }

    [Theory]
    [InlineData(DateTimeKind.Utc)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    public void DateTimeRoundTripsWithKind(DateTimeKind kind)
    {
        var value = new DateTime(2026, 12, 13, 10, 30, 15, kind).AddTicks(1234567);
        var decoded = (DateTime)DriverValueCodec.Decode(DriverValueCodec.Encode(value))!;
        Assert.Equal(value, decoded);
        Assert.Equal(kind, decoded.Kind);
    }

    [Fact]
    public void DateTimeOffsetRoundTrips()
    {
        var value = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.FromHours(2));
        Assert.Equal(value, DriverValueCodec.Decode(DriverValueCodec.Encode(value)));
    }

    [Fact]
    public void GuidAndTimeSpanRoundTrip()
    {
        var guid = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.Equal(guid, DriverValueCodec.Decode(DriverValueCodec.Encode(guid)));
        var span = TimeSpan.FromTicks(123456789);
        Assert.Equal(span, DriverValueCodec.Decode(DriverValueCodec.Encode(span)));
    }

    [Fact]
    public void DateAndTimeRoundTrip()
    {
        Assert.Equal(new DateOnly(2026, 12, 13), DriverValueCodec.Decode(DriverValueCodec.Encode(new DateOnly(2026, 12, 13))));
        Assert.Equal(new TimeOnly(10, 30, 15), DriverValueCodec.Decode(DriverValueCodec.Encode(new TimeOnly(10, 30, 15))));
    }
}
