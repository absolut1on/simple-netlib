using SimpleTcp;

namespace SimpleTcp.Tests;

// RFC 6298 section 2, with granularity G = 1 ms so the numbers are easy to follow.
public class RtoEstimatorTests
{
    private static RtoEstimator Estimator(int initial = 1000, int min = 0, int max = 60000) =>
        new(initialMs: initial, minMs: min, maxMs: max, granularityMs: 1);

    [Test]
    public void Before_any_sample_the_timeout_is_the_initial_one()
    {
        Assert.That(Estimator(initial: 1000).RtoMs, Is.EqualTo(1000));
    }

    [Test]
    public void First_sample_sets_SRTT_to_R_and_RTTVAR_to_half_R()
    {
        var estimator = Estimator();
        estimator.AddSample(100);
        // RTO = SRTT + 4 * RTTVAR = 100 + 4 * 50
        Assert.That(estimator.RtoMs, Is.EqualTo(300));
    }

    [Test]
    public void Later_samples_are_smoothed()
    {
        var estimator = Estimator();
        estimator.AddSample(100);
        estimator.AddSample(200);
        // RTTVAR = 3/4 * 50 + 1/4 * |100 - 200| = 62.5
        // SRTT   = 7/8 * 100 + 1/8 * 200      = 112.5
        // RTO    = 112.5 + 4 * 62.5           = 362.5, rounded up
        Assert.That(estimator.RtoMs, Is.EqualTo(363));
    }

    [Test]
    public void Computed_timeout_is_clamped_to_min_and_max()
    {
        var low = Estimator(min: 1000);
        low.AddSample(10);
        var high = Estimator(max: 2000);
        high.AddSample(5000);

        Assert.Multiple(() =>
        {
            Assert.That(low.RtoMs, Is.EqualTo(1000));
            Assert.That(high.RtoMs, Is.EqualTo(2000));
        });
    }

    [Test]
    public void Backoff_doubles_up_to_the_max()
    {
        var estimator = Estimator(initial: 300, max: 1000);
        estimator.Backoff();
        int once = estimator.RtoMs;
        estimator.Backoff();
        int twice = estimator.RtoMs;

        Assert.Multiple(() =>
        {
            Assert.That(once, Is.EqualTo(600));
            Assert.That(twice, Is.EqualTo(1000));
        });
    }

    [Test]
    public void A_new_sample_replaces_a_backed_off_timeout()
    {
        var estimator = Estimator();
        estimator.Backoff();
        estimator.AddSample(100);
        Assert.That(estimator.RtoMs, Is.EqualTo(300));
    }
}
