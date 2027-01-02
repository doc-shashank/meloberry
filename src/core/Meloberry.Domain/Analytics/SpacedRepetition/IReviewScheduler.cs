namespace Meloberry.Domain.Analytics.SpacedRepetition;

public interface IReviewScheduler
{
    string SchedulerId { get; }
    ReviewScheduleResult Schedule(ReviewScheduleRequest request);
}
