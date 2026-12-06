using Cedrix.Model;

namespace Cedrix.Extensions;

/// <summary>The error of an extension call. Source: spec/lean/Cedar/Spec/Value.lean, Error.</summary>
internal enum ExtensionErrorKind
{
    /// <summary>No error.</summary>
    None,

    /// <summary>spec/lean/Cedar/Spec/ExtFun.lean, res: a constructor string that does not parse.</summary>
    ExtensionError,

    /// <summary>spec/lean/Cedar/Spec/ExtFun.lean, call: arguments that match no case, wrong arity included.</summary>
    TypeError,
}

/// <summary>The result of an extension call: a value or an error, never an exception.</summary>
internal readonly struct ExtensionResult
{
    private ExtensionResult(Value? value, ExtensionErrorKind error)
    {
        Value = value;
        Error = error;
    }

    /// <summary>The value; null on error.</summary>
    public Value? Value { get; }

    /// <summary>The error; <see cref="ExtensionErrorKind.None"/> on success.</summary>
    public ExtensionErrorKind Error { get; }

    public static ExtensionResult Ok(Value value) => new(value, ExtensionErrorKind.None);

    public static ExtensionResult Ok(bool value) => new(new BoolValue(value), ExtensionErrorKind.None);

    public static ExtensionResult Fail(ExtensionErrorKind error) => new(null, error);
}

/// <summary>Extension function dispatch. Source: spec/lean/Cedar/Spec/ExtFun.lean, ExtFun and call.</summary>
internal static class ExtensionFunctions
{
    private static readonly ExtensionResult TypeError = ExtensionResult.Fail(ExtensionErrorKind.TypeError);
    private static readonly ExtensionResult ExtensionError = ExtensionResult.Fail(ExtensionErrorKind.ExtensionError);

    /// <summary>
    /// Calls an extension function on evaluated arguments (a method's receiver is the first argument).
    /// Source: spec/lean/Cedar/Spec/ExtFun.lean, call.
    /// </summary>
    public static ExtensionResult Call(string name, IReadOnlyList<Value> arguments)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(arguments);
        switch (name)
        {
            case "decimal":
                // call: .decimal, [.prim (.string s)] => res (Decimal.decimal s).
                return arguments is [StringValue ds]
                    ? Res(DecimalValue.Parse(ds.Value))
                    : TypeError;
            case "lessThan":
                return Compare(arguments, (a, b) => a < b);
            case "lessThanOrEqual":
                return Compare(arguments, (a, b) => a <= b);
            case "greaterThan":
                return Compare(arguments, (a, b) => a > b);
            case "greaterThanOrEqual":
                return Compare(arguments, (a, b) => a >= b);
            case "ip":
                // call: .ip, [.prim (.string s)] => res (IPAddr.ip s).
                return arguments is [StringValue ips]
                    ? Res(IpAddrValue.Parse(ips.Value))
                    : TypeError;
            case "isIpv4":
                return arguments is [IpAddrValue v4] ? ExtensionResult.Ok(v4.IsIpv4) : TypeError;
            case "isIpv6":
                return arguments is [IpAddrValue v6] ? ExtensionResult.Ok(v6.IsIpv6) : TypeError;
            case "isLoopback":
                return arguments is [IpAddrValue lb] ? ExtensionResult.Ok(lb.IsLoopback) : TypeError;
            case "isMulticast":
                return arguments is [IpAddrValue mc] ? ExtensionResult.Ok(mc.IsMulticast) : TypeError;
            case "isInRange":
                return InRange(arguments);
            case "datetime":
                // call: .datetime, [.prim (.string s)] => res (Datetime.parse s).
                return arguments is [StringValue dts] ? Res(DatetimeValue.Parse(dts.Value)) : TypeError;
            case "duration":
                // call: .duration, [.prim (.string s)] => res (Datetime.Duration.parse s).
                return arguments is [StringValue dus] ? Res(DurationValue.Parse(dus.Value)) : TypeError;
            case "offset":
                // call: .offset => res (dt.offset dur); Datetime.lean, offset: Int64.add?.
                return arguments is [DatetimeValue odt, DurationValue odu]
                    ? Res(CheckedDatetime((Int128)odt.Milliseconds + odu.Milliseconds))
                    : TypeError;
            case "durationSince":
                // call: .durationSince => res (d₁.durationSince d₂); Datetime.lean, durationSince: Int64.sub?.
                return arguments is [DatetimeValue d1, DatetimeValue d2]
                    ? Res(CheckedDuration((Int128)d1.Milliseconds - d2.Milliseconds))
                    : TypeError;
            case "toDate":
                // call: .toDate => res (dt.toDate); Datetime.lean, toDate: rounds towards negative infinity to a
                // multiple of MILLISECONDS_PER_DAY, computed as an Int and checked by datetime?.
                return arguments is [DatetimeValue tdd]
                    ? Res(CheckedDatetime((Int128)FloorDays(tdd.Milliseconds) * DurationValue.MillisecondsPerDay))
                    : TypeError;
            case "toTime":
                // call: .toTime => .ok dt.toTime; Datetime.lean, toTime: the non-negative remainder of a day.
                return arguments is [DatetimeValue ttd]
                    ? ExtensionResult.Ok(new DurationValue(PositiveRemainder(ttd.Milliseconds)))
                    : TypeError;
            case "toMilliseconds":
                // call: .toMilliseconds => .ok dur.toMilliseconds; Datetime.lean, Duration.toMilliseconds.
                return arguments is [DurationValue tms] ? ExtensionResult.Ok(new LongValue(tms.Milliseconds)) : TypeError;
            case "toSeconds":
                // Datetime.lean, Duration.toSeconds: toMilliseconds / 1000 (Int64 division truncates).
                return arguments is [DurationValue ts] ? ExtensionResult.Ok(new LongValue(ts.Milliseconds / 1000)) : TypeError;
            case "toMinutes":
                // Datetime.lean, Duration.toMinutes: toSeconds / 60.
                return arguments is [DurationValue tmi]
                    ? ExtensionResult.Ok(new LongValue(tmi.Milliseconds / 1000 / 60))
                    : TypeError;
            case "toHours":
                // Datetime.lean, Duration.toHours: toMinutes / 60.
                return arguments is [DurationValue th]
                    ? ExtensionResult.Ok(new LongValue(th.Milliseconds / 1000 / 60 / 60))
                    : TypeError;
            case "toDays":
                // Datetime.lean, Duration.toDays: toHours / 24.
                return arguments is [DurationValue td]
                    ? ExtensionResult.Ok(new LongValue(td.Milliseconds / 1000 / 60 / 60 / 24))
                    : TypeError;
            default:
                // Cedrix choice: a name that is no ExtFun is extensionError.
                return ExtensionError;
        }
    }

    /// <summary>
    /// Resolves a JSON <c>__extn</c> value. Null means an invalid value (a load failure).
    /// Source: spec/docs/_auth/entities-syntax.md, lines 89 to 91 (<c>fn</c> is called with the <c>arg</c> value).
    /// </summary>
    public static Value? Construct(string fn, string arg)
    {
        ArgumentNullException.ThrowIfNull(fn);
        ArgumentNullException.ThrowIfNull(arg);
        return fn switch
        {
            "decimal" => DecimalValue.Parse(arg),
            "ip" => IpAddrValue.Parse(arg),
            "datetime" => DatetimeValue.Parse(arg),
            "duration" => DurationValue.Parse(arg),
            // Cedrix choice: any other function is rejected (the corpus has no other).
            _ => null,
        };
    }

    /// <summary>spec/lean/Cedar/Spec/ExtFun.lean, res: none is extensionError.</summary>
    private static ExtensionResult Res(Value? value) => value is null ? ExtensionError : ExtensionResult.Ok(value);

    /// <summary>spec/lean/Cedar/Spec/Ext/Datetime.lean, datetime?: a value outside Int64 is none.</summary>
    private static DatetimeValue? CheckedDatetime(Int128 value) =>
        value < long.MinValue || value > long.MaxValue ? null : new DatetimeValue((long)value);

    /// <summary>spec/lean/Cedar/Spec/Ext/Datetime.lean, duration? (Int64.sub? in durationSince): outside Int64 is none.</summary>
    private static DurationValue? CheckedDuration(Int128 value) =>
        value < long.MinValue || value > long.MaxValue ? null : new DurationValue((long)value);

    /// <summary>
    /// spec/lean/Cedar/Spec/Ext/Datetime.lean, toDate: Int64.div truncates; a negative value with a non-zero
    /// remainder takes one day less (rounding towards negative infinity).
    /// </summary>
    private static long FloorDays(long milliseconds)
    {
        var days = milliseconds / DurationValue.MillisecondsPerDay;
        return milliseconds < 0 && milliseconds % DurationValue.MillisecondsPerDay != 0 ? days - 1 : days;
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/Ext/Datetime.lean, toTime: Int64.mod keeps the dividend's sign, a negative non-zero
    /// remainder gets MILLISECONDS_PER_DAY added.
    /// </summary>
    private static long PositiveRemainder(long milliseconds)
    {
        var rem = milliseconds % DurationValue.MillisecondsPerDay;
        return rem < 0 ? rem + DurationValue.MillisecondsPerDay : rem;
    }

    /// <summary>
    /// spec/lean/Cedar/Spec/ExtFun.lean, call (lessThan, lessThanOrEqual, greaterThan, greaterThanOrEqual): two
    /// decimals compared as integers (Decimal is Int64).
    /// </summary>
    private static ExtensionResult Compare(IReadOnlyList<Value> arguments, Func<long, long, bool> op) =>
        arguments is [DecimalValue a, DecimalValue b] ? ExtensionResult.Ok(op(a.Scaled, b.Scaled)) : TypeError;

    /// <summary>
    /// spec/lean/Cedar/Spec/ExtFun.lean, call (isInRange): a target and at least one range, all IP values; true when
    /// the target is in any range.
    /// </summary>
    private static ExtensionResult InRange(IReadOnlyList<Value> arguments)
    {
        if (arguments.Count < 2 || arguments[0] is not IpAddrValue target)
        {
            return TypeError;
        }
        var any = false;
        for (var i = 1; i < arguments.Count; i++)
        {
            if (arguments[i] is not IpAddrValue range)
            {
                return TypeError;
            }
            any |= target.InRange(range);
        }
        return ExtensionResult.Ok(any);
    }
}
