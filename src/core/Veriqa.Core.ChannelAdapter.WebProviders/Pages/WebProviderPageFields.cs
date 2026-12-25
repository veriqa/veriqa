// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.ChannelAdapter.WebProviders.Pages;

/// <summary>
/// Names and values of the fields of the forms of the page of a web provider channel, and the ids its
/// script finds the page by.
/// </summary>
internal static class WebProviderPageFields
{
    /// <summary>
    /// Field of the answer form naming the transaction the question belongs to.
    /// </summary>
    public const string Transaction = "tx";

    /// <summary>
    /// Field of the answer form carrying the answer.
    /// </summary>
    public const string Answer = "answer";

    /// <summary>
    /// Value of <see cref="Answer"/> for "Yes".
    /// </summary>
    public const string AnswerConfirm = "confirm";

    /// <summary>
    /// Value of <see cref="Answer"/> for "No".
    /// </summary>
    public const string AnswerDecline = "decline";

    /// <summary>
    /// Field of the press form carrying the payload of the pressed item, as the button carries it.
    /// </summary>
    public const string Item = "item";

    /// <summary>
    /// Field of the press form carrying the identifier the press was given when its button was drawn.
    /// </summary>
    public const string PressId = "press";

    /// <summary>
    /// Longest identifier of a press taken from a form; a longer one is not ours and is dropped.
    /// </summary>
    public const int MaxPressIdLength = 64;

    /// <summary>
    /// Id of the card of the page; its data attributes configure the page script. The script spells the
    /// same id — rename both together.
    /// </summary>
    public const string PageElementId = "veriqa-web-provider-page";

    /// <summary>
    /// Attribute of the answers of the question naming where the script draws the slider in place of
    /// "Yes": the name of the mode (<c>Mobile</c>, <c>Everywhere</c>); absent — nowhere. The script spells
    /// the same attribute and names — rename them together.
    /// </summary>
    public const string ConfirmSliderAttribute = "data-confirm-slider";

    /// <summary>
    /// Attribute of the card of a page on which the request is over and no action after the sign-in
    /// follows: the script asks the browser to close the tab as soon as the page loads, unless the tab
    /// came from the sign-in window or the confirmation page — no page is under such a tab, so it shows
    /// the outcome. The script spells the same attribute — rename both together.
    /// </summary>
    public const string ClosesTabAttribute = "data-closes-tab";

    /// <summary>
    /// Attribute of the card naming the transaction of the page, as the sign-in window and the
    /// confirmation page name it in the mark they leave in a tab they send to the channel — the
    /// identifier of the transaction. The script takes the mark only when its transaction is this one.
    /// The script spells the same attribute — rename both together.
    /// </summary>
    /// <remarks>
    /// The mark is an entry of the storage of the tab (<c>sessionStorage</c>) under the key
    /// <c>veriqa.channel-departure</c>: a JSON object of three strings — <c>tx</c>, the transaction;
    /// <c>continue</c>, where that page would go on, the callback of the window or the confirming question,
    /// rooted and with the path base, empty when it has none; and <c>return</c>, the page itself. The page
    /// of the direct way into the channel adds <c>cancel</c>, the cancel of the transaction a refusal of the
    /// provider takes (<see cref="DepartureRefused"/>): <c>url</c>, the rooted address the cancel is posted
    /// to; <c>fields</c>, the fields of the post by name; and <c>next</c>, where the tab goes once the
    /// cancel is taken — the callback of a sign-in, rooted — or <c>null</c>, when the answer to the post is
    /// the page the tab shows. The key is spelled by the script of the sign-in window too. The script of the
    /// channel page follows an address only when it is a rooted path (not a protocol-relative one), and
    /// removes the entry before it leaves; a storage that cannot be read reads as no mark.
    /// </remarks>
    public const string DepartureTransactionAttribute = "data-departure-tx";

    /// <summary>
    /// Attribute of the card naming where the page takes a tab that holds the mark of its transaction
    /// (<see cref="WebProviderDeparture"/>): <see cref="DepartureContinue"/>, <see cref="DepartureReturn"/> or
    /// <see cref="DepartureRefused"/>; absent — the page stays. The script spells the same attribute and
    /// values — rename them together.
    /// </summary>
    public const string DepartureAttribute = "data-departure";

    /// <summary>
    /// Value of <see cref="DepartureAttribute"/>: on to the <c>continue</c> address of the mark.
    /// </summary>
    public const string DepartureContinue = "continue";

    /// <summary>
    /// Value of <see cref="DepartureAttribute"/>: back to the <c>return</c> address of the mark.
    /// </summary>
    public const string DepartureReturn = "return";

    /// <summary>
    /// Value of <see cref="DepartureAttribute"/>: the provider refused the account of a live transaction —
    /// the cancel the mark names, when it names one (the direct way into the channel), else back to the
    /// <c>return</c> address of the mark.
    /// </summary>
    public const string DepartureRefused = "refused";
}
