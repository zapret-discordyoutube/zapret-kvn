using Xunit;
namespace Kvn.Tests;

/// Tests whose assertion is an amount of time. They run one by one after all the others: beside 800 tests in one process a delay of 1 s lasted 4 (three gates of 1.0.32 on 2026-12-28 and 29 stopped that way, each by another test of this kind), and that says nothing
/// about the code under test. A new test proves an order of events when it can; only one that is about time itself belongs here.
[CollectionDefinition("Timed", DisableParallelization = true)]
public class TimedTests { }
