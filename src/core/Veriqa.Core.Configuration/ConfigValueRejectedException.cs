// Copyright (c) Dmitrii Erusov
// SPDX-License-Identifier: MPL-2.0

namespace Veriqa.Core.Configuration;

/// <summary>
/// Refusal of a resolution by a setting that declares <see cref="ConfigValueRejectionPolicy.RefuseResolution"/>:
/// a level states a value the setting does not admit or that cannot be read into its type, or the level
/// itself could not be read and no successful read of it is remembered. The setting then has no effective
/// value, and the consumer decides what it refuses because of that.
/// </summary>
public sealed class ConfigValueRejectedException : Exception
{
    /// <summary>
    /// Creates the refusal. Its message names the setting and the level and never a value.
    /// </summary>
    /// <param name="keyName">Setting name.</param>
    /// <param name="level">Level the resolution was refused at.</param>
    public ConfigValueRejectedException(string keyName, ConfigLevel level)
        : base(
            $"Configuration key '{keyName}' has no usable value at level {level}: the level states a value that the "
            + "setting does not admit or that cannot be read into its type, or the level itself could not be read "
            + "and no successful read of it is remembered. The setting does not allow another value in its place.")
    {
        KeyName = keyName;
        Level = level;
    }

    /// <summary>
    /// Setting name.
    /// </summary>
    public string KeyName { get; }

    /// <summary>
    /// Level the resolution was refused at.
    /// </summary>
    public ConfigLevel Level { get; }
}
