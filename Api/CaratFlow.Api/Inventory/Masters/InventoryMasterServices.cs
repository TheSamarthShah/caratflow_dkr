using System.Text.RegularExpressions;
using CaratFlow.Api.Common.Constants;
using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.DI;
using CaratFlow.Api.Common.Exceptions;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Validation;
using CaratFlow.Api.Core.Purities;

namespace CaratFlow.Api.Inventory.Masters;

/// <summary>
/// Item categories. A category's metal is locked once a tag uses it (CFS04). Changing the tag prefix is allowed:
/// existing tags keep their numbers, new tags continue that prefix's own series.
/// </summary>
[Scoped]
public sealed partial class ItemCategoryService(ItemCategoryRepository repository, TransactionRunner transactions)
{
    public Task<PagedResult<ItemCategoryDto>> ListAsync(GridQueryRequest query, CancellationToken ct) => repository.ListAsync(query, ct);

    public async Task<ItemCategoryDto> GetAsync(long id, CancellationToken ct)
    {
        var dto = await repository.GetDtoAsync(id, ct);
        if (dto is null) AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = id });
        return dto;
    }

    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<ItemCategorySaveItem> changes, CancellationToken ct)
    {
        var (item, isAdd) = MasterSave.Single(changes, i => i.Id, i => i.RowVersion);
        var category = new ItemCategory
        {
            Id = item.Id ?? 0,
            Code = FieldErrors.Clean(item.Code)?.ToUpperInvariant() ?? "",
            Name = FieldErrors.Clean(item.Name) ?? "",
            MetalType = FieldErrors.Clean(item.MetalType)?.ToUpperInvariant() ?? "",
            TagPrefix = FieldErrors.Clean(item.TagPrefix)?.ToUpperInvariant() ?? "",
            DefaultMakingType = FieldErrors.Clean(item.DefaultMakingType)?.ToUpperInvariant(),
            DefaultMakingValue = item.DefaultMakingValue,
            IsActive = item.IsActive ?? true,
            RowVersion = item.RowVersion,
        };

        var errors = new FieldErrors();
        if (isAdd) MasterSave.Code(errors, "code", category.Code, 20);
        errors.Required("name", category.Name);
        errors.MaxLength("name", category.Name, 100);
        if (!MetalTypes.All.Contains(category.MetalType)) errors.Add(MessageCodes.FieldRequired, "metalType");
        if (!PrefixPattern().IsMatch(category.TagPrefix)) errors.Add(MessageCodes.TagPrefixInvalid, "tagPrefix");
        if ((category.DefaultMakingType is null) != (category.DefaultMakingValue is null))
            errors.Add(MessageCodes.MakingIncomplete, "defaultMakingValue");
        else if (category.DefaultMakingType is not null)
            Making.Validate(errors, "defaultMakingType", "defaultMakingValue", category.DefaultMakingType, category.DefaultMakingValue);
        errors.ThrowIfAny();

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            if (isAdd)
            {
                if (await repository.CodeExistsAsync(category.Code, scope, token))
                    AppErrors.Validation(MessageCodes.MasterCodeExists, field: "code", new { code = category.Code });
            }
            else
            {
                var stored = await repository.GetForUpdateAsync(category.Id, scope, token);
                if (stored is not { } s) { AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = category.Id }); return default!; }
                category.Code = s.Row.Code;
                if (s.InUse && category.MetalType != s.Row.MetalType) AppErrors.Validation(MessageCodes.CategoryInUse, field: "metalType");
            }

            var save = new SaveObj<ItemCategory>();
            (isAdd ? save.Add : save.Update).Add(category);
            return MasterSave.Response(await repository.SaveAsync(save, scope, token));
        }, ct);
    }

    [GeneratedRegex("^[A-Z]{1,6}$")]
    private static partial Regex PrefixPattern();
}

[Scoped]
public sealed class StoneTypeService(StoneTypeRepository repository, TransactionRunner transactions)
{
    public Task<PagedResult<StoneTypeDto>> ListAsync(GridQueryRequest query, CancellationToken ct) => repository.ListAsync(query, ct);

    public async Task<StoneTypeDto> GetAsync(long id, CancellationToken ct)
    {
        var dto = await repository.GetDtoAsync(id, ct);
        if (dto is null) AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = id });
        return dto;
    }

    public async Task<MasterSaveResponse<long>> SaveAsync(SaveObj<StoneTypeSaveItem> changes, CancellationToken ct)
    {
        var (item, isAdd) = MasterSave.Single(changes, i => i.Id, i => i.RowVersion);
        var stone = new StoneType
        {
            Id = item.Id ?? 0,
            Code = FieldErrors.Clean(item.Code)?.ToUpperInvariant() ?? "",
            Name = FieldErrors.Clean(item.Name) ?? "",
            DefaultUnit = FieldErrors.Clean(item.DefaultUnit)?.ToUpperInvariant() ?? "",
            DefaultRate = item.DefaultRate,
            IsActive = item.IsActive ?? true,
            RowVersion = item.RowVersion,
        };

        var errors = new FieldErrors();
        if (isAdd) MasterSave.Code(errors, "code", stone.Code, 20);
        errors.Required("name", stone.Name);
        errors.MaxLength("name", stone.Name, 100);
        if (!StoneUnits.All.Contains(stone.DefaultUnit)) errors.Add(MessageCodes.FieldRequired, "defaultUnit");
        errors.Decimal("defaultRate", stone.DefaultRate, precision: 12, scale: 4);
        errors.ThrowIfAny();

        return await transactions.ExecuteAsync(async (scope, token) =>
        {
            if (isAdd)
            {
                if (await repository.CodeExistsAsync(stone.Code, scope, token))
                    AppErrors.Validation(MessageCodes.MasterCodeExists, field: "code", new { code = stone.Code });
            }
            else
            {
                var stored = await repository.GetForUpdateAsync(stone.Id, scope, token);
                if (stored is null) AppErrors.NotFound(MessageCodes.MasterNotFound, new { Id = stone.Id });
                stone.Code = stored.Code;
            }

            var save = new SaveObj<StoneType>();
            (isAdd ? save.Add : save.Update).Add(stone);
            return MasterSave.Response(await repository.SaveAsync(save, scope, token));
        }, ct);
    }
}

/// <summary>Making type + value rules, shared by the category defaults and the tag.</summary>
public static class Making
{
    /// <summary>
    /// PER_GRAM is a rate per gram (up to 4 decimals, D5), PERCENT at most 100 with 3 decimals, FIXED money (2 decimals).
    /// Too many decimals is an error, never rounded.
    /// </summary>
    public static void Validate(FieldErrors errors, string typeField, string valueField, string? type, decimal? value)
    {
        if (type is null || !MakingTypes.All.Contains(type)) { errors.Add(MessageCodes.FieldRequired, typeField); return; }
        if (value is null) { errors.Add(MessageCodes.FieldRequired, valueField); return; }
        switch (type)
        {
            case MakingTypes.Percent:
                if (value > 100) errors.Add(MessageCodes.PercentTooHigh, valueField);
                else errors.Decimal(valueField, value, precision: 6, scale: 3);
                break;
            case MakingTypes.Fixed:
                errors.Decimal(valueField, value, precision: 14, scale: 2);
                break;
            default:
                errors.Decimal(valueField, value, precision: 12, scale: 4);
                break;
        }
    }
}
