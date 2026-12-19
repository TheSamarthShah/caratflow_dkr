using CaratFlow.Api.Common.Data;
using CaratFlow.Api.Common.Models;
using CaratFlow.Api.Common.Security;
using Microsoft.AspNetCore.Mvc;

namespace CaratFlow.Api.Inventory.Masters;

/// <summary>Item categories: paged list, get one, save one. No delete (D12).</summary>
[ApiController]
[Route("api/inventory/categories")]
public sealed class ItemCategoriesController(ItemCategoryService categories) : ControllerBase
{
    [HttpPost("list")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<ItemCategoryDto>>>> List([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await categories.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<ItemCategoryDto>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<ItemCategoryDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<ItemCategoryDto>.Ok(await categories.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.InventoryMasters)]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<ItemCategorySaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await categories.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}

/// <summary>Stone types: paged list, get one, save one. No delete (D12).</summary>
[ApiController]
[Route("api/inventory/stone-types")]
public sealed class StoneTypesController(StoneTypeService stones) : ControllerBase
{
    [HttpPost("list")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<IReadOnlyList<StoneTypeDto>>>> List([FromBody] GridQueryRequest query, CancellationToken ct)
    {
        var page = await stones.ListAsync(query, ct);
        return Ok(ApiResponse<IReadOnlyList<StoneTypeDto>>.Ok(page.Rows, HttpContext.TraceIdentifier, pagination: page.Meta));
    }

    [HttpGet("{id:long}")]
    [RequirePermission(Permissions.StockView)]
    public async Task<ActionResult<ApiResponse<StoneTypeDto>>> Get(long id, CancellationToken ct) =>
        Ok(ApiResponse<StoneTypeDto>.Ok(await stones.GetAsync(id, ct), HttpContext.TraceIdentifier));

    [HttpPost("save")]
    [RequirePermission(Permissions.InventoryMasters)]
    public async Task<ActionResult<ApiResponse<MasterSaveResponse<long>>>> Save(
        [FromBody] SaveObj<StoneTypeSaveItem> changes, CancellationToken ct) =>
        Ok(ApiResponse<MasterSaveResponse<long>>.Ok(await stones.SaveAsync(changes, ct), HttpContext.TraceIdentifier));
}
