namespace Neobank.Data;

public class Business
{
    public long Id { get; set; }
    public string LegalName { get; set; } = "";
    public string RegistrationNo { get; set; } = "";
    public string KybStatus { get; set; } = "PENDING";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public class AppUser
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "";
    public long? BusinessId { get; set; }
}

public class LoginOtp
{
    public long Id { get; set; }
    public string Email { get; set; } = "";
    public string CodeHash { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ConsumedAt { get; set; }
}

public class LedgerAccount
{
    public long Id { get; set; }
    public string Code { get; set; } = "";
    public string Kind { get; set; } = "";
}

public class Account
{
    public long Id { get; set; }
    public long BusinessId { get; set; }
    public long LedgerAccountId { get; set; }
    public string Currency { get; set; } = "USD";
    public string Status { get; set; } = "OPEN";
}

public class Card
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public string ProcessorToken { get; set; } = "";
    public string Last4 { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
}

public class JournalEntry
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public string EntryType { get; set; } = "";
    public string PostingKey { get; set; } = "";
    public string? ExternalRef { get; set; }
    public string? SourceRef { get; set; }
    public long? ReversesEntryId { get; set; }
    public string Description { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class JournalLine
{
    public long Id { get; set; }
    public long EntryId { get; set; }
    public long LedgerAccountId { get; set; }
    public long AmountCents { get; set; }
}

public class CardAuthorization
{
    public long Id { get; set; }
    public long CardId { get; set; }
    public string AuthRef { get; set; } = "";
    public string Merchant { get; set; } = "";
    public long AmountCents { get; set; }
    public long? SettledCents { get; set; }
    public string? SettlementRef { get; set; }
    public string Status { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class IncomingTransfer
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public string BankRef { get; set; } = "";
    public long AmountCents { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClearedAt { get; set; }
}

public class Payment
{
    public long Id { get; set; }
    public long AccountId { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public string PayeeName { get; set; } = "";
    public string PayeeAccount { get; set; } = "";
    public long AmountCents { get; set; }
    public string Status { get; set; } = "PENDING";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public class InboundEvent
{
    public string Provider { get; set; } = "";
    public string EventId { get; set; } = "";
    public string EventType { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public int DeliveryCount { get; set; }
    public string? Outcome { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset LastReceivedAt { get; set; }
}

public class OutboxMessage
{
    public long Id { get; set; }
    public string Topic { get; set; } = "";
    public string Payload { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}

public class ExternalRecord
{
    public long Id { get; set; }
    public string SourceFile { get; set; } = "";
    public string RecordType { get; set; } = "";
    public string ExternalRef { get; set; } = "";
    public long AmountCents { get; set; }
    public DateOnly RecordDate { get; set; }
}

public class OpsCase
{
    public long Id { get; set; }
    public string CaseType { get; set; } = "";
    public string SubjectRef { get; set; } = "";
    public string Details { get; set; } = "{}";
    public string Status { get; set; } = "OPEN";
    public DateTimeOffset CreatedAt { get; set; }
}

public class Correction
{
    public long Id { get; set; }
    public long CaseId { get; set; }
    public long AccountId { get; set; }
    public long AmountCents { get; set; }
    public string Reason { get; set; } = "";
    public long ProposedBy { get; set; }
    public long? ApprovedBy { get; set; }
    public string Status { get; set; } = "PROPOSED";
}

public class AuditLog
{
    public long Id { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string SubjectRef { get; set; } = "";
    public string Details { get; set; } = "{}";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

// Views
public class AccountBalance
{
    public long AccountId { get; set; }
    public long RecordedCents { get; set; }
    public long HeldCents { get; set; }
    public long PendingPaymentCents { get; set; }
    public long AvailableCents { get; set; }
    public long IncomingPendingCents { get; set; }
}

public class AccountHistory
{
    public long AccountId { get; set; }
    public long EntryId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string EntryType { get; set; } = "";
    public string Description { get; set; } = "";
    public long AmountCents { get; set; }
    public string? SourceRef { get; set; }
    public long? ReversesEntryId { get; set; }
}
