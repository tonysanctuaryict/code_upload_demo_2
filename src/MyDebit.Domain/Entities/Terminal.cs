namespace MyDebit.Domain.Entities;

public class Terminal
{
    public int Id { get; set; }
    public string? TerminalId { get; set; }
    public int MerchantId { get; set; }
    public string? MerchantCode { get; set; }
    public string? Description { get; set; }
    public string? Status { get; set; }
    public DateTime? CreatedOn { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedOn { get; set; }
    public string? UpdatedBy { get; set; }
}
