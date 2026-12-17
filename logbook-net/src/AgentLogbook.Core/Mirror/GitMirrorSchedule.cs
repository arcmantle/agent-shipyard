namespace AgentLogbook.Core.Mirror;

/// <summary>The next run of the daily Git mirror: <paramref name="At"/> is the scheduled instant, and <paramref name="Due"/> is true when it has already passed (the host starts the run at its next check).</summary>
public sealed record GitMirrorNextRun(DateTimeOffset At, bool Due);

/// <summary>
/// The day rules of the daily Git mirror. The host scheduler and <c>alog backup git status</c> share them, so status shows the run that the host starts.
/// The day is the local date of the zone. A day with a run that is done is done. A run is done when it succeeded, or when it was partial and pushed something (the skipped projects are named in status). A failed run is not done. A done run of a later day (the clock went back) also counts as done.
/// </summary>
public static class GitMirrorSchedule
{
	/// <summary>The local date of <paramref name="instant"/> in <paramref name="zone"/>.</summary>
	public static DateOnly LocalDay(DateTimeOffset instant, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, zone).DateTime);

	/// <summary>True when the last done run is on <paramref name="today"/> or on a later local day.</summary>
	public static bool IsDone(DateTimeOffset? lastDone, DateOnly today, TimeZoneInfo zone) => lastDone is { } success && LocalDay(success, zone) >= today;

	/// <summary>
	/// The instant of <paramref name="time"/> on <paramref name="day"/> in <paramref name="zone"/>. A time that does not exist (the clock jumps
	/// forward) moves to the first minute that exists, so the day is not skipped. A time that occurs twice (the clock goes back) is the first one.
	/// </summary>
	public static DateTimeOffset ScheduledInstant(DateOnly day, TimeOnly time, TimeZoneInfo zone)
	{
		var local = day.ToDateTime(time, DateTimeKind.Unspecified);
		while (zone.IsInvalidTime(local))
		{
			local = local.AddMinutes(1);
		}

		var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
		return new DateTimeOffset(local, offset);
	}

	/// <summary>True when a run is due now: the scheduled time of today has passed and no done run is on today or a later day.</summary>
	public static bool IsDue(DateTimeOffset now, TimeOnly time, DateTimeOffset? lastDone, TimeZoneInfo zone)
	{
		var today = LocalDay(now, zone);
		return now >= ScheduledInstant(today, time, zone) && !IsDone(lastDone, today, zone);
	}

	/// <summary>The next scheduled run. After a done run of today (or a later day), it is the scheduled time of the day after that day.</summary>
	public static GitMirrorNextRun Next(DateTimeOffset now, TimeOnly time, DateTimeOffset? lastDone, TimeZoneInfo zone)
	{
		var today = LocalDay(now, zone);
		if (!IsDone(lastDone, today, zone))
		{
			var scheduled = ScheduledInstant(today, time, zone);
			return new GitMirrorNextRun(scheduled, scheduled <= now);
		}

		var doneDay = LocalDay(lastDone!.Value, zone);
		return new GitMirrorNextRun(ScheduledInstant((doneDay > today ? doneDay : today).AddDays(1), time, zone), false);
	}
}
