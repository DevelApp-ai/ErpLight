using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ERP.ModelingPrimitives;

/// <summary>The type of a decision-table input (TDS v3.0 section 6.7, tier T2).</summary>
public enum DecisionValueType
{
    /// <summary>An ordinal string value.</summary>
    String,

    /// <summary>A numeric value compared invariantly.</summary>
    Number,

    /// <summary>A true or false value.</summary>
    Boolean,

    /// <summary>A calendar date without time.</summary>
    Date,
}

/// <summary>
/// The DMN hit policies the lightweight evaluator supports (TDS v3.0
/// section 6.7). First takes the topmost matching row, Unique refuses
/// when more than one row matches, Priority picks the lowest priority
/// number among matches, and Collect aggregates every match.
/// </summary>
public enum DecisionHitPolicy
{
    /// <summary>The first matching row in declaration order wins.</summary>
    First,

    /// <summary>Exactly one row must match; multiple matches are a violation.</summary>
    Unique,

    /// <summary>The matching row with the lowest priority number wins; ties fall back to declaration order.</summary>
    Priority,

    /// <summary>All matching rows are collected and aggregated per the aggregation setting.</summary>
    Collect,
}

/// <summary>The aggregation the Collect hit policy applies to the matched rows.</summary>
public enum DecisionAggregation
{
    /// <summary>No aggregation: outputs merge in rule order, later matches win.</summary>
    None,

    /// <summary>Numeric outputs are summed across the matched rows.</summary>
    Sum,

    /// <summary>Numeric outputs take the minimum across the matched rows.</summary>
    Min,

    /// <summary>Numeric outputs take the maximum across the matched rows.</summary>
    Max,

    /// <summary>The output "count" carries the number of matched rules.</summary>
    Count,
}

/// <summary>
/// The match kinds a condition cell supports. They cover the lightweight
/// DMN subset the TDS scope asks for: equality, set membership, ranges and
/// bounds for Number and Date inputs, and presence checks.
/// </summary>
public enum DecisionMatchKind
{
    /// <summary>The input equals the declared value.</summary>
    Equals,

    /// <summary>The input is one of the declared values.</summary>
    InSet,

    /// <summary>The input is between the declared bounds, inclusive; Number or Date inputs only.</summary>
    Between,

    /// <summary>The input is at least the declared value; Number or Date inputs only.</summary>
    GreaterOrEqual,

    /// <summary>The input is at most the declared value; Number or Date inputs only.</summary>
    LessOrEqual,

    /// <summary>The input is present and not blank.</summary>
    NonBlank,

    /// <summary>The input is absent, null or blank.</summary>
    Blank,

    /// <summary>The condition matches regardless of the input.</summary>
    Any,
}

/// <summary>A declared decision-table input (TDS v3.0 section 6.7, tier T2).</summary>
/// <param name="Name">The input name; the property read off the instance.</param>
/// <param name="Type">The value type used for coercion and comparisons.</param>
/// <param name="Required">True when the evaluation fails when the input is blank.</param>
public sealed record DecisionInput(
    string Name,
    DecisionValueType Type = DecisionValueType.String,
    bool Required = false);

/// <summary>
/// A condition cell of a decision-table rule. The operands are registry
/// data strings parsed against the input type; malformed operands are
/// validation issues, never silent runtime misses.
/// </summary>
/// <param name="Input">The declared input the cell constrains.</param>
/// <param name="Kind">The match kind.</param>
/// <param name="Value">The operand for Equals, GreaterOrEqual and LessOrEqual.</param>
/// <param name="Values">The member list for InSet.</param>
/// <param name="Min">The lower bound for Between.</param>
/// <param name="Max">The upper bound for Between.</param>
public sealed record DecisionCondition(
    string Input,
    DecisionMatchKind Kind,
    string? Value = null,
    IReadOnlyList<string>? Values = null,
    string? Min = null,
    string? Max = null)
{
    /// <summary>The InSet member list, empty when none were declared.</summary>
    public IReadOnlyList<string> Set => Values ?? Array.Empty<string>();
}

/// <summary>
/// An output cell of a decision-table rule. A null value means the rule
/// leaves that output unset; unset outputs are absent from the result.
/// </summary>
/// <param name="Output">The declared output name.</param>
/// <param name="Value">The output value; null leaves the output unset.</param>
public sealed record DecisionOutputCell(string Output, string? Value = null);

/// <summary>
/// A decision-table rule (one row): every condition must match for the
/// row to hit, then the output cells carry the outcome.
/// </summary>
/// <param name="Conditions">The condition cells; a rule with no conditions matches every instance.</param>
/// <param name="Outputs">The output cells.</param>
/// <param name="Priority">The priority number for the Priority hit policy; lower wins.</param>
/// <param name="Id">An optional rule identifier used in why panels; defaults to the row number.</param>
public sealed record DecisionRule(
    IReadOnlyList<DecisionCondition> Conditions,
    IReadOnlyList<DecisionOutputCell> Outputs,
    int Priority = 0,
    string? Id = null);

/// <summary>
/// A DMN-style decision table (TDS v3.0 section 6.7, milestone M17),
/// stored as registry data and evaluated server-side with a why-panel
/// trace for the frontend. The table is the single authority for tier T2
/// decision logic; the host stores versioned tenant-scoped tables and
/// evaluates documents against them.
/// </summary>
/// <param name="Code">The table code, e.g. "Discount 2026.Q4".</param>
/// <param name="Inputs">The declared inputs.</param>
/// <param name="Outputs">The declared output names.</param>
/// <param name="Rules">The rule rows in declaration order.</param>
/// <param name="HitPolicy">The hit policy deciding what matches mean.</param>
/// <param name="Aggregation">The aggregation for the Collect hit policy.</param>
/// <param name="Version">The registry version of this table.</param>
/// <param name="TenantId">The tenant the table belongs to; null means the shared base table.</param>
/// <param name="IsPublished">True when the version is published and therefore active.</param>
public sealed record DecisionTable(
    string Code,
    IReadOnlyList<DecisionInput> Inputs,
    IReadOnlyList<string> Outputs,
    IReadOnlyList<DecisionRule> Rules,
    DecisionHitPolicy HitPolicy = DecisionHitPolicy.First,
    DecisionAggregation Aggregation = DecisionAggregation.None,
    int Version = 1,
    string? TenantId = null,
    bool IsPublished = true)
{
    /// <summary>
    /// Validates the table as registry data and returns every issue found:
    /// empty identifiers, duplicate declarations, rules referencing
    /// undeclared inputs or outputs, operands that do not parse against
    /// the input type, range conditions on non-comparable inputs, inverted
    /// ranges, duplicate priorities under the Priority hit policy,
    /// identical condition sets under the Unique hit policy, aggregations
    /// outside the Collect hit policy, and non-numeric outputs under
    /// numeric aggregations.
    /// </summary>
    /// <returns>The issues found, in validation order; empty when the table is valid.</returns>
    public IReadOnlyList<string> Validate()
    {
        var issues = new List<string>();

        if (string.IsNullOrWhiteSpace(Code))
        {
            issues.Add("table code must be non-empty");
        }

        if (Inputs.Count == 0)
        {
            issues.Add("table must declare at least one input");
        }

        if (Outputs.Count == 0)
        {
            issues.Add("table must declare at least one output");
        }

        if (Rules.Count == 0)
        {
            issues.Add("table must declare at least one rule");
        }

        var inputsByName = new Dictionary<string, DecisionInput>(StringComparer.Ordinal);
        foreach (var input in Inputs)
        {
            if (string.IsNullOrWhiteSpace(input.Name))
            {
                issues.Add("input name must be non-empty");
            }
            else if (!inputsByName.TryAdd(input.Name, input))
            {
                issues.Add($"duplicate input '{input.Name}'");
            }
        }

        var outputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in Outputs)
        {
            if (string.IsNullOrWhiteSpace(output))
            {
                issues.Add("output name must be non-empty");
            }
            else if (!outputNames.Add(output))
            {
                issues.Add($"duplicate output '{output}'");
            }
        }

        if (Aggregation != DecisionAggregation.None && HitPolicy != DecisionHitPolicy.Collect)
        {
            issues.Add($"aggregation {Aggregation} only applies to the Collect hit policy");
        }

        var priorities = new HashSet<int>();
        var uniqueSignatures = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < Rules.Count; index++)
        {
            var rule = Rules[index];
            var label = rule.Id ?? $"row {index + 1}";

            foreach (var condition in rule.Conditions)
            {
                DecisionInput? declared = null;
                if (!string.IsNullOrWhiteSpace(condition.Input))
                {
                    inputsByName.TryGetValue(condition.Input, out declared);
                }

                ValidateCondition(condition, declared, label, issues);
            }

            foreach (var cell in rule.Outputs)
            {
                if (!outputNames.Contains(cell.Output))
                {
                    issues.Add($"rule '{label}' sets undeclared output '{cell.Output}'");
                }
            }

            if (HitPolicy == DecisionHitPolicy.Priority && !priorities.Add(rule.Priority))
            {
                issues.Add($"the Priority hit policy requires unique priorities (duplicate {rule.Priority} in rule '{label}')");
            }

            if (HitPolicy == DecisionHitPolicy.Unique)
            {
                var signature = string.Join(
                    "|",
                    rule.Conditions.Select(condition => string.Join(
                        ":",
                        condition.Input,
                        condition.Kind,
                        condition.Value,
                        string.Join(",", condition.Set),
                        condition.Min,
                        condition.Max)));
                if (!uniqueSignatures.Add(signature))
                {
                    issues.Add($"the Unique hit policy cannot have two rules with identical conditions (rule '{label}')");
                }
            }
        }

        if (HitPolicy == DecisionHitPolicy.Collect
            && Aggregation is DecisionAggregation.Sum or DecisionAggregation.Min or DecisionAggregation.Max)
        {
            ValidateNumericOutputs(issues);
        }

        return issues;
    }

    /// <summary>
    /// Validates the table and throws with every issue joined when it is
    /// malformed. Registry data must not silently win: the host calls
    /// this before persisting a table and the evaluator calls it before
    /// serving evaluations.
    /// </summary>
    /// <exception cref="ArgumentException">The table is malformed.</exception>
    public void EnsureValid()
    {
        var issues = Validate();
        if (issues.Count > 0)
        {
            throw new ArgumentException($"invalid decision table '{Code}': {string.Join("; ", issues)}");
        }
    }

    /// <summary>
    /// Parses a date operand leniently: an ISO date, or a culture date,
    /// both invariantly. Registry data should use ISO dates; the leniency
    /// matches the instance side so valid inputs never silently miss.
    /// </summary>
    /// <param name="text">The operand text.</param>
    /// <param name="date">The parsed date.</param>
    /// <returns>True when the text parses as a date.</returns>
    internal static bool TryParseDate(string text, out DateOnly date)
    {
        if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateTime))
        {
            date = DateOnly.FromDateTime(dateTime);
            return true;
        }

        return false;
    }

    private static void ValidateCondition(
        DecisionCondition condition,
        DecisionInput? input,
        string label,
        List<string> issues)
    {
        if (input is null)
        {
            issues.Add($"rule '{label}' references undeclared input '{condition.Input}'");
            return;
        }

        switch (condition.Kind)
        {
            case DecisionMatchKind.Equals:
                if (string.IsNullOrWhiteSpace(condition.Value))
                {
                    issues.Add($"rule '{label}': Equals on '{input.Name}' needs a value");
                }
                else if (!OperandParses(input, condition.Value))
                {
                    issues.Add($"rule '{label}': '{condition.Value}' is not a valid {input.Type} for '{input.Name}'");
                }

                break;

            case DecisionMatchKind.InSet:
                if (condition.Set.Count == 0)
                {
                    issues.Add($"rule '{label}': InSet on '{input.Name}' needs at least one value");
                }
                else
                {
                    foreach (var candidate in condition.Set)
                    {
                        if (!OperandParses(input, candidate))
                        {
                            issues.Add($"rule '{label}': '{candidate}' is not a valid {input.Type} for '{input.Name}'");
                        }
                    }
                }

                break;

            case DecisionMatchKind.Between:
                ValidateRange(input, condition.Min, condition.Max, label, issues);
                break;

            case DecisionMatchKind.GreaterOrEqual:
            case DecisionMatchKind.LessOrEqual:
                if (input.Type is not (DecisionValueType.Number or DecisionValueType.Date))
                {
                    issues.Add(
                        $"rule '{label}': {condition.Kind} needs a Number or Date input, '{input.Name}' is {input.Type}");
                }
                else if (string.IsNullOrWhiteSpace(condition.Value) || !OperandParses(input, condition.Value))
                {
                    issues.Add($"rule '{label}': '{condition.Value}' is not a valid {input.Type} for '{input.Name}'");
                }

                break;

            case DecisionMatchKind.NonBlank:
            case DecisionMatchKind.Blank:
            case DecisionMatchKind.Any:
                break;
        }
    }

    private static void ValidateRange(
        DecisionInput input,
        string? min,
        string? max,
        string label,
        List<string> issues)
    {
        if (input.Type is not (DecisionValueType.Number or DecisionValueType.Date))
        {
            issues.Add($"rule '{label}': Between needs a Number or Date input, '{input.Name}' is {input.Type}");
            return;
        }

        if (string.IsNullOrWhiteSpace(min)
            || string.IsNullOrWhiteSpace(max)
            || !OperandParses(input, min)
            || !OperandParses(input, max))
        {
            issues.Add($"rule '{label}': Between on '{input.Name}' needs valid {input.Type} bounds");
            return;
        }

        var order = input.Type == DecisionValueType.Number
            ? Comparer<double>.Default.Compare(
                double.Parse(min!, CultureInfo.InvariantCulture),
                double.Parse(max!, CultureInfo.InvariantCulture))
            : Comparer<DateOnly>.Default.Compare(
                DateOnly.Parse(min!, CultureInfo.InvariantCulture),
                DateOnly.Parse(max!, CultureInfo.InvariantCulture));
        if (order > 0)
        {
            issues.Add($"rule '{label}': Between on '{input.Name}' has min greater than max");
        }
    }

    private static bool OperandParses(DecisionInput input, string value)
    {
        return input.Type switch
        {
            DecisionValueType.String => !string.IsNullOrWhiteSpace(value),
            DecisionValueType.Number => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
            DecisionValueType.Boolean => bool.TryParse(value, out _),
            DecisionValueType.Date => TryParseDate(value, out _),
            _ => false,
        };
    }

    private void ValidateNumericOutputs(List<string> issues)
    {
        for (var index = 0; index < Rules.Count; index++)
        {
            var rule = Rules[index];
            var label = rule.Id ?? $"row {index + 1}";
            foreach (var output in Outputs)
            {
                var cell = rule.Outputs.FirstOrDefault(candidate => candidate.Output == output);
                if (cell is null || cell.Value is null)
                {
                    issues.Add($"rule '{label}' must set output '{output}' for {Aggregation} aggregation");
                }
                else if (!double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    issues.Add(
                        $"rule '{label}': output '{output}' value '{cell.Value}' is not a number for {Aggregation} aggregation");
                }
            }
        }
    }
}

/// <summary>
/// Why one rule matched: the rule identifier, the matched conditions as
/// human-readable explanation strings, and the outputs the rule sets.
/// The frontend renders these as the why panel.
/// </summary>
/// <param name="Rule">The rule identifier, or the row number when unnamed.</param>
/// <param name="Conditions">One explanation string per matched condition.</param>
/// <param name="Outputs">The outputs this rule sets.</param>
public sealed record DecisionExplanation(
    string Rule,
    IReadOnlyList<string> Conditions,
    IReadOnlyDictionary<string, string> Outputs);

/// <summary>
/// The outcome of a decision-table evaluation (TDS v3.0 section 6.7):
/// the aggregated output values plus the why-panel trace explaining
/// which rules matched and why.
/// </summary>
/// <param name="Matched">True when at least one rule hit.</param>
/// <param name="Outputs">The output values; unset outputs are absent.</param>
/// <param name="Explanations">The matched rules with their condition explanations.</param>
/// <param name="Why">The ready-made why-panel sentence.</param>
/// <param name="MatchedRuleCount">How many rules matched, also under narrowing hit policies.</param>
public sealed record DecisionResult(
    bool Matched,
    IReadOnlyDictionary<string, string> Outputs,
    IReadOnlyList<DecisionExplanation> Explanations,
    string Why,
    int MatchedRuleCount = 0);

/// <summary>
/// The lightweight DMN-style decision-table evaluator (TDS v3.0 section
/// 6.7, milestone M17). The table is registry data validated once at
/// construction; evaluation coerces the declared inputs off the instance,
/// matches rows in declaration order, then applies the hit policy and
/// builds the why-panel trace alongside the outputs.
/// </summary>
public sealed class DecisionTableEvaluator
{
    private readonly DecisionTable _table;
    private readonly Dictionary<string, DecisionInput> _inputsByName;

    /// <summary>
    /// Builds an evaluator for the given table, validating it as registry
    /// data first so malformed tables fail at the boundary, not mid-write.
    /// </summary>
    /// <param name="table">The decision table to evaluate.</param>
    public DecisionTableEvaluator(DecisionTable table)
    {
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _table.EnsureValid();
        _inputsByName = _table.Inputs.ToDictionary(input => input.Name, input => input, StringComparer.Ordinal);
    }

    /// <summary>
    /// Evaluates the instance against the table. Required inputs gate the
    /// evaluation; absent, null and blank properties are blank inputs; the
    /// hit policy then decides the outcome and the result carries the
    /// outputs, the matched-rule explanations and the why-panel sentence.
    /// </summary>
    /// <param name="instance">The entity instance to decide over; null means all inputs blank.</param>
    /// <returns>The decision result with the why-panel trace.</returns>
    public DecisionResult Evaluate(JsonObject? instance)
    {
        // Coerce every declared input off the instance; absent properties are blank.
        var values = new Dictionary<string, InputValue>(StringComparer.Ordinal);
        foreach (var input in _table.Inputs)
        {
            if (instance is not null
                && instance.TryGetPropertyValue(input.Name, out var node)
                && node is not null)
            {
                values[input.Name] = Coerce(input, node);
            }
            else
            {
                values[input.Name] = default;
            }
        }

        // Required inputs gate the whole evaluation.
        foreach (var input in _table.Inputs)
        {
            if (input.Required && values[input.Name].IsBlank)
            {
                return Fail($"required input '{input.Name}' is missing, from table '{_table.Code}'");
            }
        }

        // Match every rule in declaration order.
        var matches = new List<(DecisionRule Rule, int Index)>();
        for (var index = 0; index < _table.Rules.Count; index++)
        {
            var rule = _table.Rules[index];
            var matched = true;
            foreach (var condition in rule.Conditions)
            {
                var input = _inputsByName[condition.Input];
                if (!Matches(condition, values[condition.Input], input))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                matches.Add((rule, index));
            }
        }

        if (matches.Count == 0)
        {
            return Fail($"no rule matched in table '{_table.Code}'");
        }

        // The Unique hit policy refuses when more than one rule matches.
        if (_table.HitPolicy == DecisionHitPolicy.Unique && matches.Count > 1)
        {
            return Fail(
                $"unique hit policy violated: {matches.Count} rules matched in table '{_table.Code}'");
        }

        // The Collect hit policy aggregates every match.
        if (_table.HitPolicy == DecisionHitPolicy.Collect)
        {
            var collected = Aggregate(matches.Select(match => match.Rule).ToList());
            var explanations = matches
                .Select(match => ExplainRule(_table, match.Rule, match.Index))
                .ToArray();
            var why = BuildCollectWhy(_table, collected, matches.Count);
            return new DecisionResult(true, collected, explanations, why, matches.Count);
        }

        // The Priority hit policy picks the lowest priority number, then declaration order.
        if (_table.HitPolicy == DecisionHitPolicy.Priority)
        {
            var priorityMatch = matches
                .OrderBy(match => match.Rule.Priority)
                .ThenBy(match => match.Index)
                .First();
            return SingleResult(priorityMatch.Rule, priorityMatch.Index, matches.Count);
        }

        // First (and the single match left by Unique) take the topmost match.
        return SingleResult(matches[0].Rule, matches[0].Index, matches.Count);
    }

    private DecisionResult SingleResult(DecisionRule rule, int index, int matchedCount)
    {
        var explanation = ExplainRule(_table, rule, index);
        var outputs = new Dictionary<string, string>(explanation.Outputs);
        var why = BuildWhy(_table, outputs, explanation);
        return new DecisionResult(true, outputs, new[] { explanation }, why, matchedCount);
    }

    private IReadOnlyDictionary<string, string> Aggregate(IReadOnlyList<DecisionRule> matches)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        // Rule order: outputs merge in declaration order, later matches win.
        if (_table.Aggregation == DecisionAggregation.None)
        {
            foreach (var rule in matches)
            {
                foreach (var cell in rule.Outputs)
                {
                    if (cell.Value is not null)
                    {
                        result[cell.Output] = cell.Value;
                    }
                }
            }

            return result;
        }

        // Count: the count output carries the number of matched rules.
        if (_table.Aggregation == DecisionAggregation.Count)
        {
            result["count"] = matches.Count.ToString(CultureInfo.InvariantCulture);
            return result;
        }

        // Sum, Min and Max aggregate every declared output invariantly.
        foreach (var output in _table.Outputs)
        {
            var numbers = new List<double>();
            foreach (var rule in matches)
            {
                var cell = rule.Outputs.FirstOrDefault(candidate => candidate.Output == output);
                if (cell?.Value is not null
                    && double.TryParse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                {
                    numbers.Add(number);
                }
            }

            if (numbers.Count == 0)
            {
                continue;
            }

            var aggregated = _table.Aggregation switch
            {
                DecisionAggregation.Sum => numbers.Sum(),
                DecisionAggregation.Min => numbers.Min(),
                DecisionAggregation.Max => numbers.Max(),
                _ => throw new InvalidOperationException($"unsupported aggregation {_table.Aggregation}"),
            };
            result[output] = aggregated.ToString("R", CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static string BuildWhy(
        DecisionTable table,
        IReadOnlyDictionary<string, string> outputs,
        DecisionExplanation explanation)
    {
        // The why panel leads with the first declared output the rule sets,
        // then the matched conditions, then the table: the TDS shape is
        // "discount 5%: tier = B, orderTotal >= 10000, from table 'Discount 2026.Q4'".
        foreach (var output in table.Outputs)
        {
            if (outputs.TryGetValue(output, out var value))
            {
                return $"{output} {value}: {string.Join(", ", explanation.Conditions)}, from table '{table.Code}'";
            }
        }

        return $"rule '{explanation.Rule}' matched, from table '{table.Code}'";
    }

    private static string BuildCollectWhy(
        DecisionTable table,
        IReadOnlyDictionary<string, string> outputs,
        int matched)
    {
        if (table.Aggregation == DecisionAggregation.Count)
        {
            var count = outputs.TryGetValue("count", out var value)
                ? value
                : matched.ToString(CultureInfo.InvariantCulture);
            return $"count {count}: {matched} matched rules, from table '{table.Code}'";
        }

        foreach (var output in table.Outputs)
        {
            if (outputs.TryGetValue(output, out var value))
            {
                return $"{output} {value}: {matched} matched rules ({table.Aggregation}), from table '{table.Code}'";
            }
        }

        return $"{matched} matched rules, from table '{table.Code}'";
    }

    private static DecisionExplanation ExplainRule(DecisionTable table, DecisionRule rule, int index)
    {
        var conditions = rule.Conditions.Select(Explain).ToArray();
        var outputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cell in rule.Outputs)
        {
            if (cell.Value is not null)
            {
                outputs[cell.Output] = cell.Value;
            }
        }

        return new DecisionExplanation(rule.Id ?? $"row {index + 1}", conditions, outputs);
    }

    private static string Explain(DecisionCondition condition)
    {
        return condition.Kind switch
        {
            DecisionMatchKind.Equals => $"{condition.Input} = {condition.Value}",
            DecisionMatchKind.InSet => $"{condition.Input} in [{string.Join(", ", condition.Set)}]",
            DecisionMatchKind.Between => $"{condition.Min} <= {condition.Input} <= {condition.Max}",
            DecisionMatchKind.GreaterOrEqual => $"{condition.Input} >= {condition.Value}",
            DecisionMatchKind.LessOrEqual => $"{condition.Input} <= {condition.Value}",
            DecisionMatchKind.NonBlank => $"{condition.Input} is set",
            DecisionMatchKind.Blank => $"{condition.Input} is empty",
            _ => $"{condition.Input} matches any",
        };
    }

    private static bool Matches(DecisionCondition condition, InputValue value, DecisionInput input)
    {
        return condition.Kind switch
        {
            DecisionMatchKind.Any => true,
            DecisionMatchKind.Blank => value.IsBlank,
            DecisionMatchKind.NonBlank => !value.IsBlank,
            DecisionMatchKind.Equals => !value.IsBlank && EqualsValue(input, value, condition.Value),
            DecisionMatchKind.InSet => !value.IsBlank
                && condition.Set.Any(candidate => EqualsValue(input, value, candidate)),
            DecisionMatchKind.Between => !value.IsBlank
                && BetweenMatches(input, value, condition.Min, condition.Max),
            DecisionMatchKind.GreaterOrEqual => !value.IsBlank && CompareAtLeast(input, value, condition.Value),
            DecisionMatchKind.LessOrEqual => !value.IsBlank && CompareAtMost(input, value, condition.Value),
            _ => false,
        };
    }

    private static bool EqualsValue(DecisionInput input, InputValue value, string? operand)
    {
        if (operand is null)
        {
            return false;
        }

        return input.Type switch
        {
            DecisionValueType.String => string.Equals(value.Text, operand, StringComparison.Ordinal),
            DecisionValueType.Number =>
                double.TryParse(operand, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                && value.Number.HasValue
                && value.Number.Value == number,
            DecisionValueType.Boolean =>
                bool.TryParse(operand, out var boolean)
                && value.Bool.HasValue
                && value.Bool.Value == boolean,
            DecisionValueType.Date =>
                DecisionTable.TryParseDate(operand, out var date)
                && value.Date.HasValue
                && value.Date.Value == date,
            _ => false,
        };
    }

    private static bool BetweenMatches(DecisionInput input, InputValue value, string? min, string? max)
    {
        if (min is null || max is null)
        {
            return false;
        }

        if (input.Type == DecisionValueType.Number)
        {
            return double.TryParse(min, NumberStyles.Float, CultureInfo.InvariantCulture, out var lower)
                && double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out var upper)
                && value.Number.HasValue
                && value.Number.Value >= lower
                && value.Number.Value <= upper;
        }

        if (input.Type == DecisionValueType.Date)
        {
            return DecisionTable.TryParseDate(min, out var lower)
                && DecisionTable.TryParseDate(max, out var upper)
                && value.Date.HasValue
                && value.Date.Value >= lower
                && value.Date.Value <= upper;
        }

        return false;
    }

    private static bool CompareAtLeast(DecisionInput input, InputValue value, string? operand)
    {
        if (operand is null)
        {
            return false;
        }

        if (input.Type == DecisionValueType.Number)
        {
            return double.TryParse(operand, NumberStyles.Float, CultureInfo.InvariantCulture, out var numberBound)
                && value.Number.HasValue
                && value.Number.Value >= numberBound;
        }

        return DecisionTable.TryParseDate(operand, out var dateBound)
            && value.Date.HasValue
            && value.Date.Value >= dateBound;
    }

    private static bool CompareAtMost(DecisionInput input, InputValue value, string? operand)
    {
        if (operand is null)
        {
            return false;
        }

        if (input.Type == DecisionValueType.Number)
        {
            return double.TryParse(operand, NumberStyles.Float, CultureInfo.InvariantCulture, out var numberBound)
                && value.Number.HasValue
                && value.Number.Value <= numberBound;
        }

        return DecisionTable.TryParseDate(operand, out var dateBound)
            && value.Date.HasValue
            && value.Date.Value <= dateBound;
    }

    private static InputValue Coerce(DecisionInput input, JsonNode node)
    {
        // Blank: JSON null, empty string, or a non-scalar node.
        if (node is not JsonValue value)
        {
            return default;
        }

        if (value.TryGetValue<string>(out var text))
        {
            if (string.IsNullOrEmpty(text))
            {
                return default;
            }

            switch (input.Type)
            {
                case DecisionValueType.String:
                    return new InputValue(true, text, null, null, null);
                case DecisionValueType.Number:
                    return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber)
                        ? new InputValue(true, text, parsedNumber, null, null)
                        : default;
                case DecisionValueType.Boolean:
                    return bool.TryParse(text, out var boolean)
                        ? new InputValue(true, text, null, boolean, null)
                        : default;
                case DecisionValueType.Date:
                    return DecisionTable.TryParseDate(text, out var date)
                        ? new InputValue(true, text, null, null, date)
                        : default;
                default:
                    return default;
            }
        }

        if (value.TryGetValue<bool>(out var booleanValue))
        {
            var booleanText = booleanValue ? "true" : "false";
            return input.Type == DecisionValueType.Boolean
                ? new InputValue(true, booleanText, null, booleanValue, null)
                : new InputValue(true, booleanText, null, null, null);
        }

        // Numbers: TryGetValue<double> alone misses CLR-backed integral
        // values (e.g. an int from a JsonObject initializer), so the exact
        // CLR numeric types are tried first, then the element route that
        // covers parsed JSON documents.
        if (TryGetNumber(value, out var number, out var numberText))
        {
            return input.Type == DecisionValueType.Number
                ? new InputValue(true, numberText, number, null, null)
                : new InputValue(true, numberText, null, null, null);
        }

        if (value.TryGetValue<DateTime>(out var dateTime))
        {
            var date = DateOnly.FromDateTime(dateTime);
            var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return input.Type == DecisionValueType.Date
                ? new InputValue(true, dateText, null, null, date)
                : new InputValue(true, dateText, null, null, null);
        }

        return default;
    }

    private static bool TryGetNumber(JsonValue value, out double number, out string text)
    {
        if (value.TryGetValue<int>(out var intValue))
        {
            number = intValue;
            text = intValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            number = longValue;
            text = longValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            number = doubleValue;
            text = doubleValue.ToString("R", CultureInfo.InvariantCulture);
            return true;
        }

        if (value.TryGetValue<float>(out var floatValue))
        {
            number = floatValue;
            text = floatValue.ToString("R", CultureInfo.InvariantCulture);
            return true;
        }

        if (value.TryGetValue<decimal>(out var decimalValue))
        {
            number = (double)decimalValue;
            text = decimalValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (value.TryGetValue<JsonElement>(out var element) && element.ValueKind == JsonValueKind.Number)
        {
            number = element.GetDouble();
            text = element.GetRawText();
            return true;
        }

        number = 0;
        text = string.Empty;
        return false;
    }

    private static DecisionResult Fail(string why)
    {
        return new DecisionResult(false, new Dictionary<string, string>(), Array.Empty<DecisionExplanation>(), why, 0);
    }

    /// <summary>
    /// The coerced value of one input: blank (absent, null, empty or
    /// unparseable) or present with the text plus the typed view used
    /// for comparisons.
    /// </summary>
    private readonly record struct InputValue(
        bool Present,
        string? Text,
        double? Number,
        bool? Bool,
        DateOnly? Date)
    {
        /// <summary>True when the input is blank for matching purposes.</summary>
        public bool IsBlank => !Present;
    }
}
