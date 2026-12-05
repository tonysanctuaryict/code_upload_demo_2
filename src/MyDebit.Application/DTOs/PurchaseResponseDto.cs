namespace MyDebit.Application.DTOs;

public class PurchaseResponseDto
{
    public string TransactionUUID { get; set; } = string.Empty;
    public string TransactionNo { get; set; } = string.Empty;
    public string Status { get; set; } = "PENDING";
}
