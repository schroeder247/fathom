// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. Copyright (c) 2026 Fathom contributors. SPDX-License-Identifier: MPL-2.0
using Microsoft.Extensions.Options;

namespace Fathom;

// The leaves of the graph, validated by the framework's generator from their own annotations -- [Range],
// [Required], [ValidateObjectMembers] -- so the annotation is the one place a bound is stated. The graph's
// walker (SnmpEnvironmentGraphValidator) calls these at every level it visits, prefixing each failure with
// where it is; the walker itself stays hand-written because scopes nest inside scopes and the generator
// emits a static walk. Cross-member rules (a deadline shorter than a timeout) and durations stay with the
// walker: an annotation cannot say them. No validator for a scope or a target: the generator would walk
// their rows too and report a row without saying which, and saying which is the walker's whole point.

[OptionsValidator]
internal sealed partial class SnmpBreakerOptionsValidator : IValidateOptions<SnmpBreakerOptions>;

[OptionsValidator]
internal sealed partial class SnmpChannelOptionsValidator : IValidateOptions<SnmpChannelOptions>;

[OptionsValidator]
internal sealed partial class SnmpDiscoverOptionsValidator : IValidateOptions<SnmpDiscoverOptions>;

[OptionsValidator]
internal sealed partial class SnmpExchangeOptionsValidator : IValidateOptions<SnmpExchangeOptions>;
