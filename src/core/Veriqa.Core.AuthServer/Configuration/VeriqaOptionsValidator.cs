// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Options;

using Veriqa.Core.AuthServer.UI;

namespace Veriqa.Core.AuthServer.Configuration;

/// <summary>
/// Validator of the root Veriqa configuration (SPEC-012 §8.1).
/// Performs critical checks at application startup via ValidateOnStart.
/// <para>
/// The type is internal: it is consumed only through the public IValidateOptions&lt;VeriqaOptions&gt;
/// contract it implements, and it is registered by AddVeriqaConfiguration, which is internal to this
/// assembly.
/// </para>
/// <para>
/// The claim levels a client entry STATES are not judged here: a level the binder cannot convert is a
/// lost value of that entry (<see cref="OidcClientValidationRules.LostValueFailures"/>), which makes its
/// client unavailable rather than stopping the host.
/// </para>
/// </summary>
internal sealed class VeriqaOptionsValidator : IValidateOptions<VeriqaOptions>
{
    /// <summary>
    /// Process-wide registry of the auth-window languages.
    /// </summary>
    private readonly IAuthPageLanguageRegistry _languageRegistry;

    /// <summary>
    /// Creates the root configuration validator.
    /// </summary>
    /// <param name="languageRegistry">Registry of the auth-window languages.</param>
    public VeriqaOptionsValidator(IAuthPageLanguageRegistry languageRegistry)
    {
        _languageRegistry = languageRegistry;
    }

    /// <summary>
    /// Validates the root Veriqa configuration.
    /// </summary>
    /// <param name="name">Options instance name.</param>
    /// <param name="options">Options instance to validate.</param>
    /// <returns>Validation result.</returns>
    public ValidateOptionsResult Validate(string? name, VeriqaOptions options)
    {
        // The method performs critical configuration checks

        var failures = new List<string>();

        // Default language validation: must be in the supported languages registry
        ValidateLocalization(options.Localization, failures);

        if (failures.Count > 0)
        {
            return ValidateOptionsResult.Fail(failures);
        }

        return ValidateOptionsResult.Success;
    }

    /// <summary>
    /// Checks that the default language is in the data-driven supported languages registry
    /// (SPEC-007 UI-080). The registry is derived from the locale files actually shipped by the
    /// host, so a language claimed in the configuration but not backed by data fails the start
    /// (fail-fast, SPEC-012 §8.1) instead of silently rendering an English page.
    /// The pseudo-locale is excluded: it is a layout test locale, not a configurable default.
    /// </summary>
    /// <param name="localization">Localization settings.</param>
    /// <param name="failures">Failure list to append to.</param>
    private void ValidateLocalization(LocalizationOptions localization, List<string> failures)
    {
        // The method checks that the default language code is valid
        // Normalization (Localization ??= new) is done in VeriqaOptionsPostConfigure

        var configurableLanguages = _languageRegistry.ConfigurableLanguages;

        // Ordinal membership, the configured value is not normalized — an unexpected casing ("RU")
        // is a configuration defect and is reported as such, not silently accepted.
        if (localization.DefaultLanguage is null
            || !configurableLanguages.Contains(localization.DefaultLanguage))
        {
            var supported = string.Join(", ", configurableLanguages.Order(StringComparer.Ordinal));
            failures.Add(
                $"Veriqa:Localization:DefaultLanguage contains an unsupported language " +
                $"'{localization.DefaultLanguage}'. Allowed values: {supported}.");
        }
    }
}
