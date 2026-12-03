// Monthly cost budget with alerts at 50 / 80 / 100 EUR (HANDOFF §9 guardrails).
// Amount is in the subscription's billing currency — EUR on the owner's subscription.
targetScope = 'subscription'

param budgetName string = 'budget-santa-factory'
param amount int = 100
@description('First day of the budget period (must be the 1st of a month; cannot be moved later once created).')
param startDate string = '2026-12-01'
param contactEmails array = []

var thresholds = [ 50, 80, 100 ]

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: budgetName
  properties: {
    category: 'Cost'
    amount: amount
    timeGrain: 'Monthly'
    timePeriod: { startDate: startDate }
    notifications: toObject(thresholds, t => 'actual-${t}eur', t => {
      enabled: true
      operator: 'GreaterThanOrEqualTo'
      threshold: (t * 100) / amount // percentage of the budget amount → 50/80/100 EUR
      thresholdType: 'Actual'
      contactEmails: contactEmails
      contactRoles: [ 'Owner' ]
      locale: 'en-us'
    })
  }
}
