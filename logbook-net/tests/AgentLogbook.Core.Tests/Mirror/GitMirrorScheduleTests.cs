using AgentLogbook.Core.Mirror;

namespace AgentLogbook.Core.Tests.Mirror;

/// <summary>The day rules that the host scheduler and <c>alog backup git status</c> share.</summary>
public class GitMirrorScheduleTests
{
	private static readonly TimeOnly Noon = new(12, 0);

	private static DateTimeOffset At(int day, int hour, int minute) => new(2026, 12, day, hour, minute, 0, TimeSpan.Zero);

	private static TimeZoneInfo NewYork()
	{
		try
		{
			return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
		}
		catch (TimeZoneNotFoundException)
		{
			return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
		}
	}

	[Test]
	public async Task Before_the_time_with_no_success_the_next_run_is_today_and_not_due()
	{
		var next = GitMirrorSchedule.Next(At(16, 11, 59), Noon, null, TimeZoneInfo.Utc);

		await Assert.That(next).IsEqualTo(new GitMirrorNextRun(At(16, 12, 0), false));
		await Assert.That(GitMirrorSchedule.IsDue(At(16, 11, 59), Noon, null, TimeZoneInfo.Utc)).IsFalse();
	}

	[Test]
	public async Task After_the_time_with_no_success_today_the_run_is_due_now()
	{
		var next = GitMirrorSchedule.Next(At(16, 15, 0), Noon, At(15, 12, 0), TimeZoneInfo.Utc);

		await Assert.That(next).IsEqualTo(new GitMirrorNextRun(At(16, 12, 0), true));
		await Assert.That(GitMirrorSchedule.IsDue(At(16, 15, 0), Noon, At(15, 12, 0), TimeZoneInfo.Utc)).IsTrue();
	}

	[Test]
	public async Task A_success_today_moves_the_next_run_to_tomorrow()
	{
		var next = GitMirrorSchedule.Next(At(16, 15, 0), Noon, At(16, 12, 0), TimeZoneInfo.Utc);

		await Assert.That(next).IsEqualTo(new GitMirrorNextRun(At(17, 12, 0), false));
		await Assert.That(GitMirrorSchedule.IsDue(At(16, 15, 0), Noon, At(16, 12, 0), TimeZoneInfo.Utc)).IsFalse();
	}

	[Test]
	public async Task A_success_of_a_later_day_after_the_clock_went_back_moves_the_next_run_to_the_day_after_it()
	{
		var next = GitMirrorSchedule.Next(At(16, 13, 0), Noon, At(18, 12, 0), TimeZoneInfo.Utc);

		await Assert.That(next).IsEqualTo(new GitMirrorNextRun(At(19, 12, 0), false));
		await Assert.That(GitMirrorSchedule.IsDue(At(17, 13, 0), Noon, At(18, 12, 0), TimeZoneInfo.Utc)).IsFalse();
	}

	[Test]
	public async Task The_local_date_of_the_zone_decides_the_day()
	{
		var zone = TimeZoneInfo.CreateCustomTimeZone("plus10", TimeSpan.FromHours(10), "plus10", "plus10");

		// 20:00 UTC on the 16th is 06:00 local on the 17th: the run of the 17th is at 12:00 local, that is 02:00 UTC.
		var next = GitMirrorSchedule.Next(At(16, 20, 0), Noon, At(16, 1, 0), zone);

		await Assert.That(next.At.UtcDateTime).IsEqualTo(At(17, 2, 0).UtcDateTime);
		await Assert.That(next.Due).IsFalse();
	}

	[Test]
	public async Task A_time_in_the_spring_forward_gap_moves_to_the_first_minute_that_exists_and_a_repeated_time_is_the_first_one()
	{
		var zone = NewYork();

		// 2026-03-08: the clock jumps from 02:00 to 03:00 at 07:00 UTC. 02:30 does not exist.
		var gap = GitMirrorSchedule.ScheduledInstant(new DateOnly(2026, 3, 8), new TimeOnly(2, 30), zone);
		// 2026-11-01: 01:30 occurs twice, at 05:30 UTC and at 06:30 UTC.
		var twice = GitMirrorSchedule.ScheduledInstant(new DateOnly(2026, 11, 1), new TimeOnly(1, 30), zone);

		await Assert.That(gap.UtcDateTime).IsEqualTo(new DateTime(2026, 3, 8, 7, 0, 0, DateTimeKind.Utc));
		await Assert.That(twice.UtcDateTime).IsEqualTo(new DateTime(2026, 11, 1, 5, 30, 0, DateTimeKind.Utc));
	}

	[Test]
	public async Task The_next_run_after_a_success_on_a_daylight_saving_change_day_uses_the_new_offset()
	{
		var zone = NewYork();
		var success = new DateTimeOffset(2026, 3, 7, 12, 0, 0, TimeSpan.FromHours(-5));

		// On 2026-03-08 the clock is at 10:00 UTC (06:00 local, -4 after 07:00 UTC). The success of the 7th is done, so the run of the 8th is next.
		var next = GitMirrorSchedule.Next(new DateTimeOffset(2026, 3, 8, 10, 0, 0, TimeSpan.Zero), Noon, success, zone);

		await Assert.That(next.At.UtcDateTime).IsEqualTo(new DateTime(2026, 3, 8, 16, 0, 0, DateTimeKind.Utc));
		await Assert.That(next.Due).IsFalse();
	}
}
