using System.Text.Json;

public sealed partial class BaselineTests
{
    // Use this only with disposable synthetic fixtures. Exclude source text, actor
    // and recipient IDs, account details, paths, and transport diagnostics.
    private void S25Evidence(string phase, Pilot pilot, FakeKimia fake)
    {
        var state = pilot.Snapshot();
        output.WriteLine("S25_EVIDENCE " + JsonSerializer.Serialize(new
        {
            phase,
            holds = state.Allocations.SelectMany(allocation => allocation.Shares)
                .Select(share => new { share.OrderId, share.AmountIrr, share.RemainingIrr, share.ReleasedIrr }),
            balances = state.Orders.Select(order => new { order.Id, order.StoredAmountIrr, order.StoredPaidIrr }),
            payments = state.PaymentClaims.Select(claim => new { claim.Id, claim.BankStatus, claim.FinancialState }),
            references = PostedPairs(fake).Select(pair => new { pair.OperationKey, pair.RefA, pair.RefB, pair.AmountIrr }),
            posting = state.Postings.Select(operation => new { operation.PaymentId, operation.State, operation.Reason }),
            delivery = RuntimeStore.PostingOutbox(state).Select(entry => entry.Status),
            timing = state.TimingCases.Select(item => new { item.Timing.Reason, item.HeldIrr, item.Status }),
            nonPaymentReports = state.NonPaymentReports.Count,
            legacyEntries = state.Entries.Count
        }));
    }
}
