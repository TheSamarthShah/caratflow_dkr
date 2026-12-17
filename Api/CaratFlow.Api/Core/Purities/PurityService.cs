using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;

namespace CaratFlow.Api.Core.Purities;

/// <summary>
/// Purity master (core.metal_purities). Code is locked after create. Once a tag uses a purity, its touch and metal
/// are locked: every stored fine weight was computed from that touch (migration 110 refuses it too, CFS03).
/// Never deleted (D12): deactivate.
/// </summary>
[Scoped]
public sealed class PurityService(PurityRepository repository, TransactionRunner transactions)
{
    public Task<PagedResult<PurityDto>> ListAsync(GridQueryRequest query, CancellationToken ct) => repository.ListAsync(query, ct);

    public async Task<PurityDto> GetAsync(long id, CancellationToken ct)
    {
        var dto = await repository.GetDtoAsync(id, ct);
        if (dto is null) AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = id });
        return dto;
    }

    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<PuritySaveItem> changes, CancellationToken ct)
    {
        var (item, isAdd) = MasterSave.Single(changes, i => i.Id, i => i.RowVersion);
        var purity = new Purity
        {
            Id = item.Id ?? 0,
            Code = FieldErrors.Clean(item.Code)?.ToUpperInvariant() ?? "",
            Name = FieldErrors.Clean(item.Name) ?? "",
            MetalType = FieldErrors.Clean(item.MetalType)?.ToUpperInvariant() ?? "",
            TouchPercent = item.TouchPercent ?? 0,
            IsFineReference = item.IsFineReference,
            IsActive = item.IsActive ?? true,
            RowVersion = item.RowVersion,
        };
        Validate(purity, item, isAdd);

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            if (isAdd)
            {
                if (await repository.CodeExistsAsync(purity.Code, scope, token))
                    AppErrors.Validation(MessageCodes.MasterCodeExists, field: "code", new { code = purity.Code });
            }
            else
            {
                var stored = await repository.GetForUpdateAsync(purity.Id, scope, token);
                if (stored is not { } s) { AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = purity.Id }); return default!; }
                purity.Code = s.Row.Code;
                if (s.InUse && purity.TouchPercent != s.Row.TouchPercent)
                    AppErrors.Validation(MessageCodes.PurityInUse, field: "touchPercent");
                if (s.InUse && purity.MetalType != s.Row.MetalType)
                    AppErrors.Validation(MessageCodes.PurityInUse, field: "metalType");
            }

            var save = new SaveObj<Purity>();
            (isAdd ? save.Add : save.Update).Add(purity);
            return MasterSave.Response(await repository.SaveAsync(save, scope, token));
        }, ct);
    }

    private static void Validate(Purity p, PuritySaveItem raw, bool isAdd)
    {
        var errors = new FieldErrors();
        if (isAdd) MasterSave.Code(errors, "code", p.Code, 20);
        errors.Required("name", p.Name);
        errors.MaxLength("name", p.Name, 60);
        if (!MetalTypes.All.Contains(p.MetalType)) errors.Add(MessageCodes.FieldRequired, "metalType");
        if (raw.TouchPercent is null) errors.Add(MessageCodes.FieldRequired, "touchPercent");
        else if (raw.TouchPercent <= 0) errors.Add(MessageCodes.ValueMustBePositive, "touchPercent");
        else if (raw.TouchPercent > 100) errors.Add(MessageCodes.PercentTooHigh, "touchPercent");
        else errors.Decimal("touchPercent", raw.TouchPercent, precision: 6, scale: 3);
        errors.ThrowIfAny();
    }
}
