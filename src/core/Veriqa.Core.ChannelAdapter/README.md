# Veriqa.Core.ChannelAdapter

**One way to plug in every messaging app.**

- Telegram, WhatsApp, Instagram, Messenger, WeChat, Viber, MAX and Email are switched on by
  configuration, and a channel of your own plugs in the same way, without changes to the core.
- Your users scan a QR code on the sign-in page (on a phone, they tap a button) and confirm the
  sign-in with no password and no SMS code.
- Your users can also sign in with a QR code or a button through a Google or Apple account and 80+
  other services, with the
  [`Veriqa.Core.ChannelAdapter.WebProviders`](https://www.nuget.org/packages/Veriqa.Core.ChannelAdapter.WebProviders)
  package.
- Your users can sign in this way on a computer, a TV, a kiosk or any other device that can show a
  QR code.

![Signing in on a computer with Telegram: the sign-in window shows a QR code, the phone camera scans it, the user taps Confirm in the Telegram chat, and the chat replies "Sign-in confirmed".](https://gitlab.com/veriqa/veriqa/-/raw/main/gallery-and-docs/media/readme/en-telegram-cross-device.webp)

[Gallery](https://gitlab.com/veriqa/veriqa/-/blob/main/gallery-and-docs/README.md) · [Live demo](https://veriqa.app/demo?lang=en) · [Source code](https://gitlab.com/veriqa/veriqa) · Open source under [MPL-2.0](https://gitlab.com/veriqa/veriqa/-/blob/main/LICENSE)

Part of [Veriqa](https://veriqa.app), an open-source project for passwordless
authentication through popular messaging apps and email, over standard OpenID Connect.
Documentation: [Channels](https://veriqa.app/docs/guides/channels).

## Use cases

- **Passwordless sign-in and sign-up.** Your users scan a QR code or tap a button instead of typing a
  password, and a new user signs up with the same action.
  [Passwordless sign-in](https://veriqa.app/docs/scenarios/passwordless-login)
- **Second factor and action confirmation.** Your product asks the user to confirm a sensitive action
  with one tap in their messaging app, with no code to type.
  [Second factor and step-up](https://veriqa.app/docs/scenarios/step-up)
- **AI agents.** A risky agent step runs only after a person approves it in their own messaging app.
  [Approving AI agent actions](https://veriqa.app/docs/scenarios/agent-approvals)
- **Replacing SMS codes.** Your users confirm the sign-in with a button in their messaging app, and
  you pay no SMS charges. [Replacing SMS codes](https://veriqa.app/docs/scenarios/sms-replacement)
- **A direct channel to the user.** The same sign-in gives your product a channel for notifications.
  [Sign-in and channel linking](https://veriqa.app/docs/scenarios/channel-linking)
- **Leads and feedback without CAPTCHA.** Your site gets a confirmed contact instead of an address
  typed into a field.
  [Leads and feedback without CAPTCHA](https://veriqa.app/docs/scenarios/lead-capture)
- **Surfaces with no keyboard.** A smart TV, a set-top box or a kiosk shows a QR code, and the user
  types nothing. [Sign-in surfaces](https://veriqa.app/docs/scenarios/surfaces)

[All use cases](https://veriqa.app/docs/scenarios/overview)

## About this package

The channel contour of Veriqa: the registration SPI every channel plugs into, the webhook
pipeline and the settings resolution seam. The channels themselves — the ones shipped with the
product and a third-party one alike — live in their own packages and bring their own platform SDK,
so this package depends on no channel platform at all.

## Packages

Two ways to install the channels, and both are ordinary NuGet:

```bash
# the base set in one package: Telegram, WhatsApp, Email (plus this contour)
dotnet add package Veriqa.Core.BaseChannels
# the other channel packages (Max, Instagram, Messenger, WeChat, Viber) are outside the
# metapackage — install the ones you need explicitly
dotnet add package Veriqa.Core.ChannelAdapter.Max

# or take only the channel you actually use — nothing else arrives with it
dotnet add package Veriqa.Core.ChannelAdapter.Email
```

| Package | Contents | Platform dependency |
|---|---|---|
| `Veriqa.Core.ChannelAdapter` | the contour: `AddChannel`, the webhook pipeline, channel settings | none |
| `Veriqa.Core.ChannelAdapter.Telegram` | the Telegram channel | `Telegram.Bot` |
| `Veriqa.Core.ChannelAdapter.WhatsApp` | the WhatsApp channel (Meta Cloud API or Twilio) | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.Max` | the MAX channel | `Max.BotClient` |
| `Veriqa.Core.ChannelAdapter.Instagram` | the Instagram channel | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.Messenger` | the Messenger channel | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.WeChat` | the WeChat channel | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.Viber` | the Viber channel | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.Email` | the Email channel | `MailKit`, `QRCoder` |
| `Veriqa.Core.ChannelAdapter.Http` | HTTP channels: a channel whose adapter runs as a separate service, added by configuration | none — plain HTTP |
| `Veriqa.Core.ChannelAdapter.Redis` | Redis-backed channel stores (multiple replicas) | `StackExchange.Redis` |
| `Veriqa.Core.BaseChannels` | metapackage: the contour + Telegram, WhatsApp, Email | — |

`Veriqa.Core.AuthServer` depends on the contour only, so no channel library reaches a host through
it: a deployment that signs users in through Telegram alone never receives a mail library.
Installing both the metapackage and a separate channel is fine — NuGet resolves it to one copy.

## Registration

The registration call does not change with the package it arrives from: every `Add*` is an
extension method in this assembly's own namespace.

Register the adapters through the AuthServer facade:

```csharp
authServer.AddChannelAdapters(adapters =>
{
    adapters.AddTelegram();  // Telegram channel
    adapters.AddWhatsApp();  // WhatsApp channel
    adapters.AddMax();       // MAX channel
    adapters.AddEmail();     // Email channel (magic-link)
});
```

A host that needs only the settings of the channels — an admin API reading their values through the
configuration resolver, with no channel running in it — registers their configuration half instead:

```csharp
builder.Services.AddVeriqaChannelConfiguration(builder.Configuration, adapters =>
{
    adapters.AddTelegram();
    adapters.AddEmail();
});
```

It registers, for every channel added, the binding and the start-up validation of its section, the
catalog of its keys, the core level of those keys and its core-level declaration, plus the catalogs of
the channel contour and the canonical resolver. It registers no hosted service (polling, webhook
set-up), no client, adapter or webhook route, whatever `Enabled` says — a channel enabled in its
section is still reported enabled in `Channels.Enabled`. In a host that also runs
`AddVeriqaChannelAdapters` (directly or through `AddVeriqaAuthServer`), such a channel added only here
has no adapter behind it: the start-up diagnostics warn about it, and the host refuses to start unless
its `InboundVerification` level is declared, as for any enabled channel. The call is idempotent and combines with
`AddVeriqaChannelAdapters` in one host in either order and with overlapping channel sets: nothing is
registered twice, and a channel added to `AddVeriqaChannelAdapters` still runs. Only the `Add*` methods
of the eight built-in channels are supported there: `AddHttpChannels`, `AddWebProviders` and
`AddChannel` throw `InvalidOperationException`, and the `Use*` replacements (`UseWhatsAppProvider`,
`UseRedisChannelStores`) are not meant for it. A Generic or Web Host is expected. Known limitation: the
overridable texts of the Email pages and of the channels' buttons come with the working half of their
channel, so such a host does not recognize an `AuthPage.Texts` override of them.

## Replacing a shipped implementation

The shipped implementations of the public channel ports — `IEmailActionTokenStore`,
`IEmailOutboundSender`, `IWhatsAppProvider` — are registered with `TryAddSingleton`, so **your
registration always wins over the built-in default and the result does not depend on call
order**:

```csharp
// 1. A plain registration made before AddVeriqaChannelAdapters (directly or through
//    AddVeriqaAuthServer, which calls it): yours is already in the collection, so the
//    shipped default is not added at all.
builder.Services.AddSingleton<IEmailActionTokenStore, MyActionTokenStore>();
builder.Services.AddVeriqaAuthServer(configuration, environment, authServer =>
    authServer.AddChannelAdapters(adapters => adapters.AddEmail()));

// 2. RemoveAll + Add after AddVeriqa* — still supported, unchanged.
builder.Services.RemoveAll<IEmailActionTokenStore>();
builder.Services.AddSingleton<IEmailActionTokenStore, MyActionTokenStore>();
```

This is the same discipline the AuthServer extension points follow — see
`Veriqa.Core.AuthServer/README.md`, "Substitution does not depend on call order".

> A port consumed as `IEnumerable<T>` is not covered by this: `IChannelAdapter` collects every
> registration rather than picks one, so a host adds to it with a plain registration and
> replaces nothing.

> Neither is an explicitly requested implementation: `UseRedisChannelStores` (see
> "Multiple replicas") registers its three stores unconditionally, precisely so that it beats the
> `TryAdd`-ed defaults in either call order. A host that wants its own store of one of those ports
> while using the satellite replaces it with `RemoveAll` + `Add` after the call.

## Multiple replicas

The contour keeps three stores of its own, and their shipped implementations are in-process:
`IChannelPromptMessageStore` (the chat a transaction was started from, with the references to the
in-channel prompt and to the phone number request sent into it),
`IEmailActionTokenStore` and `IEmailPushCorrelationStore` (the Email channel's Pull tokens, Push
correlations and inbound-mail deduplication). One replica is fine. Two are not: a magic link opened
on replica B finds no token minted on replica A, an inbound email is not matched to its
transaction, and an expiry that lands on the other instance is not reported to the chat — the
prompt keeps its buttons and a waiting phone number request stays.

Deploying more than one replica — install the Redis satellite and wire all three ports with one
call:

```bash
dotnet add package Veriqa.Core.ChannelAdapter.Redis
```

```csharp
authServer.AddChannelAdapters(adapters =>
{
    adapters.AddEmail();

    adapters.UseRedisChannelStores(redis =>
    {
        // Leave empty to reuse an IConnectionMultiplexer already registered in the container.
        redis.Configuration = "localhost:6379";
    });
});
```

Unlike the shipped defaults, these three registrations are unconditional, so the result does not
depend on whether the call comes before or after `AddEmail()`. Without the call nothing changes —
the in-process defaults stay. Setting `Configuration` while another component registers a non-keyed
`IConnectionMultiplexer` stops the host at start-up with an error naming both connections by their
endpoints, logical database, TLS settings and sentinel master name (credentials are never printed),
rather than quietly sending the channel stores to the other Redis. The check runs when the host
starts, so it holds whichever of the two registrations came first.

Key prefixes and the deduplication window are `RedisChannelStoreOptions`; record lifetimes are not,
because they belong to the stored entity — a token and a correlation live until their own
`ExpiresAt`, prompt coordinates until the longest transaction the engine can create has expired and
the expiry event that consumes them has had time to be published.

## Supported channels

| Channel | Delivery | Notes |
|---|---|---|
| Telegram | Bot API (webhook or long polling) | Full support. |
| MAX | Bot API (webhook or long polling) | Full support. |
| WhatsApp | Meta Cloud API or Twilio | Two shipped providers, picked by `Provider`; a custom one can be registered. |
| Instagram | Instagram API with Instagram Login (webhook) | Instagram Direct; Advanced Access for users without a role on the Meta app. |
| Messenger | Messenger Platform (webhook) | The chat with a Facebook Page; Advanced Access for users without a role on the Meta app. |
| WeChat | Official Account API (webhook) | A verified Service Account; plaintext message mode only. |
| Viber | Viber Bot API (webhook) | Verified against a mock of the Bot API only. |
| Email | SMTP or a custom sender (via DI) | A magic link or the one-tap email, not a pushed prompt. |

A third-party channel is registered exactly the same way — through `AddChannel` on the same builder —
and declared in the host with a `CoreChannelDeclaration`: without it the sign-in page does not offer
the channel. See the [custom channel adapter guide](https://veriqa.app/docs/guides/custom-channel-adapter). Nothing in this package treats a shipped channel
differently from one you wrote.

## WhatsApp: the shipped providers and a custom one

WhatsApp delivery ships with two providers — the **Meta Cloud API** (`MetaCloudApi`, the default) and
**Twilio** (`Twilio`); `Veriqa:Channels:WhatsApp:Provider` picks the one that is registered.
A host plugs its own delivery provider with `UseWhatsAppProvider<TProvider>()` on the channel adapter
builder — before or after `AddWhatsApp()`, the last call wins. A provider names itself with a code
(`WhatsAppProviderNames` holds the shipped ones), and `Veriqa:Channels:WhatsApp:Provider` declares the
code the installation expects. The two are compared at startup: a mismatch stops the host with an
error naming both codes, so the declared and the actual delivery path never diverge silently.

Verifying an inbound webhook and parsing its format belong to the provider, not to the adapter: the
Meta Cloud API checks `X-Hub-Signature-256`, Twilio checks `X-Twilio-Signature`, and a custom provider
implements both members of `IWhatsAppProvider` for its own platform. The user is identified by the
business-scoped user ID (BSUID): a custom provider fills `WhatsAppInboundMessage.SenderUserId` — a message
without it is refused — and receives the BSUID as the recipient of every outbound message.

## Email

The email channel delivers a magic-link email or receives the one-tap email the user sends, rather
than pushing a confirmation prompt, so the generic push/webhook adapter methods do not apply to it.
Its inbound and outbound flows use the dedicated email endpoints and the SMTP or custom outbound
sender. Currently supported outbound providers are `Smtp` and `Custom` (registered via DI).

## License

Mozilla Public License 2.0 — see the `LICENSE` file in the repository root; the package carries
the `MPL-2.0` license expression in its metadata.

---
Veriqa™ — © Dmitrii Erusov. Sources and mirrors: https://veriqa.app · devs@veriqa.app
