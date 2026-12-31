Feature: Daily Insights Aggregation
  As a CGM Link user
  I want completed days to be aggregated into daily summaries while old raw records are pruned
  So that long-term insights stay fast and accurate without keeping old raw readings for graphing

  Scenario: 90 days of readings, treatments, and injections are aggregated, pruned past 30 days, and served by insights
    Given 90 days of readings, treatments, and injections exist for the user
    When I record the 90-day insights baseline before aggregation
    And the data aggregation and pruning service runs
    Then 90 daily insight summaries exist and raw records older than 30 days are pruned
    And pruned readings are not returned by the graphing endpoint
    And the 90-day insights match the pre-aggregation baseline
    And insights for a purely pruned historical window are still served accurately
