// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using DispHub.Localization;
using DispHub.Platform.Store;
using DispHub.Services;
using Microsoft.Extensions.Time.Testing;

namespace DispHub.Tests.App;

public sealed class ProPriceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Midnight15th = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-GB");

    [Theory]
    [InlineData(0, 0, 14)] // ends at midnight
    [InlineData(1, 0, 14)] // midnight UTC in Amsterdam: the 15th has barely begun
    [InlineData(9, 12, 15)] // noon UTC in Tokyo: most of the 15th is still on sale
    [InlineData(-5, 23, 15)] // 18:00 in New York
    [InlineData(0, 12, 14)]
    public void Sale_NamesTheLastDayItLastsForMostOfWhereTheBuyerIs(int zoneHours, int endHour, int lastDay)
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(zoneHours), "test", "test");
        var ends = new DateTimeOffset(2026, 12, 15, endHour, 0, 0, TimeSpan.Zero);

        string? text = ProPrice.Sale(new ProOffer("$3.99", "$5.99", ends), Now, zone, English);

        string expected = new DateTime(2026, 12, lastDay, 0, 0, 0, DateTimeKind.Unspecified).ToString("M", English);
        Assert.Equal(Loc.Format("Pro_Sale", "$3.99", expected, "$5.99"), text);
    }

    [Fact]
    public void Sale_WithoutAnEnd_GivesTheUsualPrice() =>
        Assert.Equal(
            Loc.Format("Pro_SaleOpen", "$3.99", "$5.99"),
            ProPrice.Sale(new ProOffer("$3.99", "$5.99"), Now, TimeZoneInfo.Utc, English));

    [Theory]
    [InlineData(null)]
    [InlineData("$3.99")]
    public void Sale_NoneWithoutALowerPrice(string? usual) =>
        Assert.Null(ProPrice.Sale(new ProOffer("$3.99", usual, Midnight15th), Now, TimeZoneInfo.Utc, English));

    [Fact]
    public void Sale_NoneOnceItEnded() =>
        Assert.Null(ProPrice.Sale(new ProOffer("$3.99", "$5.99", Midnight15th), Midnight15th, TimeZoneInfo.Utc, English));

    [Fact]
    public async Task Refresh_PutsThePriceOnTheButtonAndTheSaleInThePitch()
    {
        var license = new FakeLicenseService(startAsPro: false) { Offer = new ProOffer("$3.99", "$5.99", Midnight15th) };
        var price = new ProPrice(license, new FakeTimeProvider(Now));

        await price.RefreshAsync();

        Assert.Equal($"{Loc.Get("Common_GetPro")} · $3.99", price.ButtonText);
        Assert.True(price.HasSale);
        Assert.StartsWith(Loc.Get("Pro_LongPitch"), price.Pitch);
        Assert.EndsWith(price.SaleText, price.Pitch);
    }

    [Fact]
    public async Task Refresh_WithoutAPrice_SaysGetPro()
    {
        var license = new FakeLicenseService(startAsPro: false) { Offer = null };
        var price = new ProPrice(license, new FakeTimeProvider(Now));

        await price.RefreshAsync();

        Assert.Equal(Loc.Get("Common_GetPro"), price.ButtonText);
        Assert.False(price.HasSale);
        Assert.Equal(Loc.Get("Pro_LongPitch"), price.Pitch);
    }

    [Fact]
    public async Task Refresh_LeavesTheStoreAloneForProOwners()
    {
        var license = new CountingLicense();
        var price = new ProPrice(license, new FakeTimeProvider(Now));

        await price.RefreshAsync();

        Assert.Equal(0, license.Asked);
    }

    private sealed class CountingLicense : ILicenseService
    {
        public int Asked { get; private set; }
        public bool IsPro => true;
        public bool CanPurchase => true;
        public bool IsKnown => true;

        public event EventHandler? Changed
        {
            add { /* Never changes. */ }
            remove { /* Never changes. */ }
        }

        public Task InitializeAsync() => Task.CompletedTask;
        public Task<PurchaseResult> PurchaseProAsync(nint windowHandle) => Task.FromResult(PurchaseResult.AlreadyOwned);

        public Task<ProOffer?> GetProOfferAsync()
        {
            Asked++;
            return Task.FromResult<ProOffer?>(new ProOffer("$5.99"));
        }

        public Task<bool> RequestReviewAsync(nint windowHandle) => Task.FromResult(false);
        public Task<IReadOnlyList<TipOption>> GetTipsAsync() => Task.FromResult<IReadOnlyList<TipOption>>([]);
        public Task<PurchaseResult> TipAsync(string offerToken, nint windowHandle) => Task.FromResult(PurchaseResult.Failed);
    }
}
