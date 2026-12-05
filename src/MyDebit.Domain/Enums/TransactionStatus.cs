namespace MyDebit.Domain.Enums;

public enum TransactionStatus
{
    INIT,
    SENT,
    APPROVED,
    DECLINED,
    REVERSED,
    TIMEOUT,
    FAILED
}
