using System.Runtime.CompilerServices;

// Preserve regression coverage for historical allocations and future linked orders.
// S12 exposes no command that creates an allocation.
internal static class LegacyOrderFixture
{
    internal static Order Add(Pilot pilot, Order order)
    {
        lock (Gate(pilot))
        {
            State(pilot).Orders.Add(order);
            Save(pilot, null);
            return order;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "gate")]
    private static extern ref object Gate(Pilot pilot);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "state")]
    private static extern ref PilotState State(Pilot pilot);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "Save")]
    private static extern void Save(Pilot pilot, long? updateId);
}
