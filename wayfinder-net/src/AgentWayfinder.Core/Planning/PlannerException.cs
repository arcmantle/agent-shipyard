namespace AgentWayfinder.Core.Planning;

public enum PlannerErrorKind
{
	Unavailable,
	Timeout,
	BudgetExceeded,
	ModelUnavailable,
	SpendLimitExceeded,
	InvalidResponse,
	PromptBudgetExceeded,
	ResponseBudgetExceeded,
}

public sealed class PlannerException : Exception
{
	public PlannerException()
	{
		ErrorKind = PlannerErrorKind.Unavailable;
	}

	public PlannerException(string message)
		: base(message)
	{
		ErrorKind = PlannerErrorKind.Unavailable;
	}

	public PlannerException(string message, Exception innerException)
		: base(message, innerException)
	{
		ErrorKind = PlannerErrorKind.Unavailable;
	}

	public PlannerException(PlannerErrorKind errorKind, string message)
		: base(message)
	{
		ErrorKind = errorKind;
	}

	public PlannerException(PlannerErrorKind errorKind, string message, Exception innerException)
		: base(message, innerException)
	{
		ErrorKind = errorKind;
	}

	public PlannerErrorKind ErrorKind { get; }
}
