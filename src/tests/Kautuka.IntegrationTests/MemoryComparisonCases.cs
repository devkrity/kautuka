namespace Kautuka.IntegrationTests;

internal static class MemoryComparisonCases
{
    internal static readonly (string Id, string Content, string Exact, string Natural)[] Original =
        [
            ("lunch", "I usually have soup or salad for lunch.", "Which soup?", "What should I eat this afternoon?"),
            ("invoice", "Acme invoices require a purchase order.", "Acme invoices?", "What paperwork does Acme need before payment?"),
            ("seat", "My preferred airplane seat is the aisle.", "Preferred airplane seat?", "Where should I sit on the flight?"),
            ("stack", "I use Python for payroll scripts.", "Payroll scripts?", "Which language should handle payroll automation?")
        ];
    internal static readonly string[] Empty = ["What is 18 times 7?", "Explain lunar eclipses.", "Translate hello into German.", "What is binary search?"];
    internal static readonly (string Id, string Content, string Exact, string Natural)[] Additional =
    [
        ("parcel", "Deliveries belong behind the side gate.", "Side gate?", "Where should couriers put my parcel?"),
        ("coffee", "I like dark roast coffee.", "Dark roast?", "How strong do I brew my morning drink?"),
        ("discount", "Northstar discounts require Maya's approval.", "Northstar discounts?", "Who signs off a discount for Northstar?"),
        ("vendor", "Vendor invoices are paid within thirty days.", "Vendor invoices?", "When do we settle a supplier bill?")
    ];
    internal const string Weak = "What dressing goes best with a Caesar?";
}
