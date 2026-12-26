Feature: FatSecret Data Compliance
  As a CGM Link operator
  I want external FatSecret data to be minimally stored and removed after expiry
  So that CGM Link complies with FatSecret's 24-hour caching and storage requirements

  Scenario: Search results are not cached in the nutrition cache database
    When I search external ingredients for "cheerios"
    Then the search results include product "fs-100"
    And the nutrition cache database contains 0 products

  Scenario: Cached products and servings are removed after expiry while permanent meal identities remain
    Given an unexpired product "keep-1" with serving "s-keep" exists in the nutrition cache database
    When I look up external ingredient "fs-100" twice
    And I look up external ingredient by barcode "0001234567890" twice
    And I create a meal "Breakfast" with external product "fs-100" serving "srv-1" and quantity 2
    Then FatSecret was called 1 time for product lookup
    And FatSecret was called 1 time for barcode lookup
    And the primary database stores only identity "fatsecret" / "fs-100" / "srv-1" and aggregated meal totals 200 calories, 40 carbs, 6 protein, 4 fat
    And the nutrition cache database contains products "keep-1", "fs-100", "fs-200"
    When the cache expires and the cleanup service runs
    Then the nutrition cache database contains only product "keep-1" and serving "s-keep"
    And the primary database still contains 1 nutrition ingredient and 1 meal
    When I look up external ingredient "fs-100" again
    Then FatSecret was called 2 times for product lookup
