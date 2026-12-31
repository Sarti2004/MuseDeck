using System.Globalization;
using System.Numerics;
using MuseDeck.Services;

namespace MuseDeck.Variables;

internal static class DurationName
{
	private static readonly string[] Names =
		["Longa", "Breve", "Whole", "Half", "Quarter", "Eighth", "16th", "32nd", "64th", "128th", "256th", "512th", "1024th"];

	private const int MaxDots = 4;

	public static string? Of(BridgeDuration? duration) => Split(duration).Name;

	public static int? Dots(BridgeDuration? duration) => Split(duration).Dots;

	private static (string? Name, int? Dots) Split(BridgeDuration? duration)
	{
		if (duration is not { Numerator: > 0, Denominator: > 0 })
		{
			return (null, null);
		}

		var divisor = (int)BigInteger.GreatestCommonDivisor(duration.Numerator, duration.Denominator);
		var numerator = duration.Numerator / divisor;
		var denominator = duration.Denominator / divisor;

		// With n dots a duration is 2^(n+1) - 1 times its last dot's: 3/8 is a quarter and an eighth.
		var shift = BitOperations.TrailingZeroCount(numerator);
		var odd = numerator >> shift;
		var dots = BitOperations.Log2((uint)odd);
		var index = 2 + BitOperations.Log2((uint)denominator) - shift - dots;
		return BitOperations.IsPow2(denominator) && BitOperations.IsPow2(odd + 1) && dots <= MaxDots && index >= 0 && index < Names.Length
			? (Names[index], dots)
			: (string.Create(CultureInfo.InvariantCulture, $"{numerator}/{denominator}"), null);
	}
}
