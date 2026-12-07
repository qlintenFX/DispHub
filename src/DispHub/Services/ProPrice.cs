// Copyright (c) 2026 The DispHub Authors
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DispHub.Localization;
using DispHub.Platform.Store;

namespace DispHub.Services;

/// <summary>
/// Pro's price and any sale, as the Get Pro buttons, cards and dialogs show them. The Store is only asked when a
/// window shows Pro, never from the tray; until it answers the buttons just say Get Pro.
/// </summary>
public sealed partial class ProPrice(ILicenseService license, TimeProvider time) : ObservableObject
{
    [ObservableProperty]
    public partial string ButtonText { get; private set; } = Loc.Get("Common_GetPro");

    /// <summary>The sale and when it ends, or empty when there's none.</summary>
    [ObservableProperty]
    public partial string SaleText { get; private set; } = "";

    [ObservableProperty]
    public partial bool HasSale { get; private set; }

    /// <summary>What Pro adds, followed by the sale.</summary>
    [ObservableProperty]
    public partial string Pitch { get; private set; } = Loc.Get("Pro_LongPitch");

    private Task? _refreshing;

    /// <summary>Asks the Store for the price (it keeps the answer for an hour); joins a request already on its way.</summary>
    public Task RefreshAsync()
    {
        if (!license.CanPurchase || license.IsPro)
            return Task.CompletedTask;
        if (_refreshing is { IsCompleted: false } running)
            return running;
        return _refreshing = LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            Show(await license.GetProOfferAsync());
        }
        catch (Exception)
        {
            // The buttons keep saying what they said.
        }
    }

    private void Show(ProOffer? offer)
    {
        string getPro = Loc.Get("Common_GetPro");
        ButtonText = offer is null ? getPro : $"{getPro} · {offer.Price}";
        SaleText = offer is null ? "" : Sale(offer, time.GetUtcNow(), time.LocalTimeZone, Loc.Culture) ?? "";
        HasSale = SaleText.Length > 0;
        Pitch = HasSale ? $"{Loc.Get("Pro_LongPitch")} {SaleText}" : Loc.Get("Pro_LongPitch");
    }

    /// <summary>
    /// "$3.99 until 14 December, then $5.99.", naming the sale's last day where the buyer is, with the month in
    /// <paramref name="culture"/>; null without a sale or once it has ended.
    /// </summary>
    public static string? Sale(ProOffer offer, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        if (string.IsNullOrEmpty(offer.UsualPrice) || offer.UsualPrice == offer.Price)
            return null;
        if (offer.SaleEnds is not { } ends)
            return Loc.Format("Pro_SaleOpen", offer.Price, offer.UsualPrice);
        if (ends <= now)
            return null;
        // The last day the sale lasts for most of, where the buyer is: a sale ending at midnight UTC ends at 01:00 in
        // Amsterdam, so that day doesn't count. Better to promise a day too few than one too many.
        DateTime end = TimeZoneInfo.ConvertTime(ends.AddTicks(-1), zone).DateTime;
        string lastDay = (end.Hour < 12 ? end.Date.AddDays(-1) : end.Date).ToString("M", culture);
        return Loc.Format("Pro_Sale", offer.Price, lastDay, offer.UsualPrice);
    }
}
