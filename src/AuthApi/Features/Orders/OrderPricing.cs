namespace AuthApi.Features.Orders;

internal static class OrderPricing
{
    /// <summary>
    /// Allocates an order-level discount across order lines proportionally by gross amount.
    /// When <paramref name="appliesTo"/> is <c>"categories"</c>, only lines whose category is in
    /// <paramref name="eligibleCategoryIds"/> receive a share; the last eligible line absorbs rounding remainder.
    /// </summary>
    public static (double DiscountAmount, double LineTotal)[] AllocateItemDiscounts(
        IReadOnlyList<(long VariantId, long CategoryId, double Gross)> lines,
        double orderDiscount,
        string? appliesTo,
        IReadOnlyCollection<long>? eligibleCategoryIds)
    {
        var result = new (double DiscountAmount, double LineTotal)[lines.Count];
        if (lines.Count == 0) return result;

        if (orderDiscount <= 0)
        {
            for (var i = 0; i < lines.Count; i++)
                result[i] = (0, lines[i].Gross);
            return result;
        }

        var categoryScoped = string.Equals(appliesTo, "categories", StringComparison.Ordinal);
        var eligibleIndices = new List<int>(lines.Count);
        double eligibleSubtotal = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            var isEligible = !categoryScoped
                || (eligibleCategoryIds is not null && eligibleCategoryIds.Contains(lines[i].CategoryId));
            if (isEligible)
            {
                eligibleIndices.Add(i);
                eligibleSubtotal += lines[i].Gross;
            }
            else
            {
                result[i] = (0, lines[i].Gross);
            }
        }

        if (eligibleIndices.Count == 0 || eligibleSubtotal <= 0)
        {
            for (var i = 0; i < lines.Count; i++)
                result[i] = (0, lines[i].Gross);
            return result;
        }

        double allocatedSoFar = 0;
        var lastEligiblePos = eligibleIndices.Count - 1;
        for (var pos = 0; pos < eligibleIndices.Count; pos++)
        {
            var idx = eligibleIndices[pos];
            var gross = Math.Max(0, lines[idx].Gross);
            double itemDiscount;
            if (pos == lastEligiblePos)
            {
                itemDiscount = Math.Clamp(Math.Max(0, orderDiscount - allocatedSoFar), 0, gross);
            }
            else
            {
                var raw = Math.Round(gross / eligibleSubtotal * orderDiscount, MidpointRounding.AwayFromZero);
                var maxRemaining = Math.Max(0, orderDiscount - allocatedSoFar);
                itemDiscount = Math.Clamp(raw, 0, Math.Min(gross, maxRemaining));
            }

            allocatedSoFar += itemDiscount;
            result[idx] = (itemDiscount, Math.Max(0, gross - itemDiscount));
        }

        var targetDiscount = Math.Min(orderDiscount, eligibleSubtotal);
        var leftover = targetDiscount - allocatedSoFar;
        if (leftover > 0)
        {
            foreach (var idx in eligibleIndices)
            {
                if (leftover <= 0) break;
                var gross = Math.Max(0, lines[idx].Gross);
                var currentDiscount = result[idx].DiscountAmount;
                var room = gross - currentDiscount;
                if (room <= 0) continue;

                var extra = Math.Min(leftover, room);
                var updatedDiscount = currentDiscount + extra;
                result[idx] = (updatedDiscount, Math.Max(0, gross - updatedDiscount));
                leftover -= extra;
            }
        }

        return result;
    }

    public static double ResolveShippingDiscount(
        double subtotal, double discountAmount, double shippingFee, double shippingDiscount, double totalAmount) =>
        shippingDiscount > 0
            ? shippingDiscount
            : Math.Max(0, shippingFee - Math.Max(0, totalAmount - (subtotal - discountAmount)));

    public static double NetShippingRevenue(double subtotal, double discountAmount, double totalAmount) =>
        Math.Max(0, totalAmount - (subtotal - discountAmount));
}
