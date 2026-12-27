using Semanticus.Dax.Syntax;

namespace Semanticus.Dax.Formatting.Internal;

/// <summary>
/// Converts a full-fidelity <see cref="SyntaxNode"/> tree into a Wadler-Lindig <see cref="Doc"/> tree,
/// preserving every token and comment while applying idiomatic DAX layout rules.
/// </summary>
internal sealed class DaxDocBuilder
{
    private static readonly HashSet<string> MultiLinePreferredFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "CALCULATE",
        "CALCULATETABLE",
        "SUMMARIZECOLUMNS",
        "SUMMARIZE",
        "ADDCOLUMNS",
        "SELECTCOLUMNS",
        "SWITCH",
        "WINDOW",
        "DATATABLE",
        "TREATAS"
    };

    private readonly DaxFormatOptions _options;
    private readonly Doc _openParenGap;
    private readonly Doc _parenInnerFlat;

    internal DaxDocBuilder(DaxFormatOptions options)
    {
        _options = options;
        _openParenGap = options.SpaceBeforeOpenParen ? Doc.Space : Doc.Empty;
        _parenInnerFlat = options.SpaceInsideParentheses ? Doc.Space : Doc.Empty;
    }

    internal Doc BuildRoot(CompilationUnitSyntax root)
    {
        var parts = new List<Doc>(8);
        switch (root)
        {
            case ExpressionCompilationUnitSyntax exprUnit:
                if (HasToken(exprUnit.LeadingEqualsToken))
                {
                    parts.Add(FormatToken(exprUnit.LeadingEqualsToken));
                    parts.Add(Doc.Space);
                }
                parts.Add(FormatNode(exprUnit.Expression));
                AppendEofComments(parts, exprUnit.EndOfFileToken);
                break;

            case VisualCalculationCompilationUnitSyntax vcUnit:
                if (HasToken(vcUnit.LeadingEqualsToken))
                {
                    parts.Add(FormatToken(vcUnit.LeadingEqualsToken));
                    parts.Add(Doc.Space);
                }
                parts.Add(FormatNode(vcUnit.Expression));
                AppendEofComments(parts, vcUnit.EndOfFileToken);
                break;

            case UdfBodyCompilationUnitSyntax udfUnit:
                parts.Add(FormatNode(udfUnit.Lambda));
                AppendEofComments(parts, udfUnit.EndOfFileToken);
                break;

            case FormulaDefinitionCompilationUnitSyntax formulaUnit:
                if (HasToken(formulaUnit.DefinitionKeyword))
                {
                    parts.Add(FormatToken(formulaUnit.DefinitionKeyword));
                    parts.Add(Doc.Space);
                }
                if (formulaUnit.TargetName is not null)
                {
                    parts.Add(FormatNode(formulaUnit.TargetName));
                    parts.Add(Doc.Space);
                }
                if (HasToken(formulaUnit.EqualsToken))
                {
                    parts.Add(FormatToken(formulaUnit.EqualsToken));
                    parts.Add(FormatAssignedExpression(formulaUnit.Expression));
                }
                else
                {
                    parts.Add(FormatNode(formulaUnit.Expression));
                }
                AppendEofComments(parts, formulaUnit.EndOfFileToken);
                break;

            case QueryCompilationUnitSyntax queryUnit:
                BuildQueryUnit(parts, queryUnit);
                AppendEofComments(parts, queryUnit.EndOfFileToken);
                break;

            default:
                parts.Add(FormatNode(root));
                AppendEofComments(parts, root.EndOfFileToken);
                break;
        }

        return Doc.Concat(parts);
    }

    private void BuildQueryUnit(List<Doc> parts, QueryCompilationUnitSyntax query)
    {
        var hasPrevious = false;
        if (query.DefineSection is not null)
        {
            parts.Add(FormatDefineSection(query.DefineSection));
            hasPrevious = true;
        }

        if (query.VisualShape is not null)
        {
            if (hasPrevious) parts.Add(Doc.BlankLine);
            parts.Add(FormatVisualShapeClause(query.VisualShape));
            hasPrevious = true;
        }

        foreach (var stmt in query.Statements)
        {
            if (hasPrevious) parts.Add(Doc.BlankLine);
            parts.Add(FormatNode(stmt));
            hasPrevious = true;
        }
    }

    private Doc FormatDefineSection(DefineSectionSyntax define)
    {
        var parts = new List<Doc>(define.Definitions.Count * 2 + 2)
        {
            FormatToken(define.DefineKeyword)
        };

        if (define.Definitions.Count > 0)
        {
            var bodyParts = new List<Doc>(define.Definitions.Count * 2);
            for (var i = 0; i < define.Definitions.Count; i++)
            {
                if (i > 0)
                {
                    var prevMulti = IsMultiLineDefinition(define.Definitions[i - 1]);
                    var currMulti = IsMultiLineDefinition(define.Definitions[i]);
                    bodyParts.Add(prevMulti || currMulti ? Doc.BlankLine : Doc.HardLine);
                }
                bodyParts.Add(FormatNode(define.Definitions[i]));
            }

            parts.Add(Doc.Indent(Doc.Concat(Doc.HardLine, Doc.Concat(bodyParts))));
        }

        return Doc.Concat(parts);
    }

    private static bool IsMultiLineDefinition(QueryDefinitionSyntax def) => def switch
    {
        MeasureDefinitionSyntax m => m.Annotations.Count > 0 || m.Expression is VariableExpressionSyntax,
        ColumnDefinitionSyntax c => c.Annotations.Count > 0 || c.Expression is VariableExpressionSyntax,
        TableDefinitionSyntax t => t.Annotations.Count > 0 || t.Expression is VariableExpressionSyntax,
        FunctionDefinitionSyntax f => f.Annotations.Count > 0 || f.Lambda.Body is VariableExpressionSyntax,
        MParameterDefinitionSyntax mp => mp.Annotations.Count > 0,
        EntityDefinitionSyntax e => e.Annotations.Count > 0,
        QueryVariableDefinitionSyntax v => v.Initializer is VariableExpressionSyntax,
        _ => false
    };

    private Doc FormatNode(SyntaxNode node) => node switch
    {
        IdentifierNameSyntax id => FormatToken(id.Identifier),
        QuotedNameSyntax q => FormatToken(q.Identifier),
        BracketedNameSyntax b => FormatToken(b.Identifier),
        QualifiedNameSyntax qual => Doc.Concat(FormatNode(qual.Qualifier), FormatNode(qual.Name)),
        DottedNameSyntax dotted => FormatDottedName(dotted),

        LiteralExpressionSyntax lit => FormatToken(lit.Token),
        MissingExpressionSyntax missing => FormatFallback(missing),

        ParenthesizedExpressionSyntax paren => FormatParenthesized(paren),
        PrefixUnaryExpressionSyntax unary => FormatPrefixUnary(unary),
        BinaryExpressionSyntax binary => FormatBinaryChain(binary),
        MembershipExpressionSyntax membership => Doc.Group(Doc.Concat(
            FormatNode(membership.Left),
            Doc.Space,
            FormatToken(membership.InKeyword),
            Doc.Space,
            FormatNode(membership.Right))),
        VariationExpressionSyntax variation => Doc.Concat(
            FormatNode(variation.Column),
            FormatToken(variation.DotToken),
            FormatNode(variation.Variation)),
        CallExpressionSyntax call => FormatCallExpression(call),
        VariableExpressionSyntax varExpr => FormatVariableExpression(varExpr),
        TableConstructorExpressionSyntax table => FormatTableConstructor(table),
        RowConstructorExpressionSyntax row => FormatRowConstructor(row),
        LambdaExpressionSyntax lambda => FormatLambda(lambda),

        ArgumentSyntax arg => FormatNode(arg.Expression),
        OmittedArgumentSyntax => Doc.Empty,
        VariableDeclarationSyntax decl => FormatVariableDeclaration(decl),
        ReturnClauseSyntax ret => FormatReturnClause(ret),
        ParameterListSyntax paramList => FormatParameterList(paramList),
        ParameterSyntax param => FormatParameter(param),
        ParameterTypeClauseSyntax typeClause => FormatParameterTypeClause(typeClause),
        ParameterHintSyntax hint => FormatToken(hint.Token),
        DefaultValueClauseSyntax defVal => Doc.Concat(FormatToken(defVal.EqualsToken), Doc.Space, FormatNode(defVal.Expression)),

        DefineSectionSyntax define => FormatDefineSection(define),
        DefinitionAnnotationSyntax ann => Doc.Concat(
            FormatToken(ann.NameToken),
            Doc.Space,
            FormatToken(ann.EqualsToken),
            Doc.Space,
            FormatNode(ann.Value)),
        MeasureDefinitionSyntax m => FormatAnnotatedDefinition(m.MeasureKeyword, m.Name, m.EqualsToken, m.Expression, m.Annotations),
        ColumnDefinitionSyntax c => FormatAnnotatedDefinition(c.ColumnKeyword, c.Name, c.EqualsToken, c.Expression, c.Annotations),
        TableDefinitionSyntax t => FormatAnnotatedDefinition(t.TableKeyword, t.Name, t.EqualsToken, t.Expression, t.Annotations),
        FunctionDefinitionSyntax f => FormatAnnotatedDefinition(f.FunctionKeyword, f.Name, f.EqualsToken, f.Lambda, f.Annotations),
        MParameterDefinitionSyntax mp => FormatAnnotatedDefinition(mp.MParameterKeyword, mp.Name, mp.EqualsToken, mp.Expression, mp.Annotations),
        EntityDefinitionSyntax e => FormatAnnotatedDefinition(e.EntityKeyword, e.Name, e.EqualsToken, e.Expression, e.Annotations),
        QueryVariableDefinitionSyntax qv => Doc.Concat(
            FormatToken(qv.VarKeyword),
            Doc.Space,
            FormatToken(qv.Identifier),
            Doc.Space,
            FormatToken(qv.EqualsToken),
            FormatAssignedExpression(qv.Initializer)),

        EvaluateStatementSyntax eval => FormatEvaluateStatement(eval),
        OrderByClauseSyntax orderBy => FormatOrderByClause(orderBy),
        OrderByItemSyntax orderItem => HasToken(orderItem.DirectionToken)
            ? Doc.Concat(FormatNode(orderItem.Expression), Doc.Space, FormatToken(orderItem.DirectionToken))
            : FormatNode(orderItem.Expression),
        StartAtClauseSyntax startAt => FormatStartAtClause(startAt),
        VisualShapeClauseSyntax visualShape => FormatVisualShapeClause(visualShape),
        VisualAxisClauseSyntax axis => FormatVisualAxisClause(axis),
        VisualGroupClauseSyntax group => FormatVisualListClause(group.GroupKeyword, group.Items),
        VisualTotalClauseSyntax total => FormatVisualListClause(total.TotalKeyword, total.Items),
        VisualDensifyClauseSyntax densify => Doc.Concat(FormatToken(densify.DensifyKeyword), Doc.Space, FormatNode(densify.ColumnName)),
        UnknownStatementSyntax unknown => FormatUnknownStatement(unknown),

        _ => FormatFallback(node)
    };

    private Doc FormatDottedName(DottedNameSyntax dotted)
    {
        var segs = dotted.Segments;
        if (segs.Count == 0) return Doc.Empty;
        var parts = new List<Doc>(segs.Count * 2 - 1);
        for (var i = 0; i < segs.Count; i++)
        {
            if (i > 0)
            {
                var sep = segs.GetSeparator(i - 1);
                if (HasToken(sep)) parts.Add(FormatToken(sep));
            }
            parts.Add(FormatNode(segs[i]));
        }
        return Doc.Concat(parts);
    }

    private Doc FormatParenthesized(ParenthesizedExpressionSyntax paren)
    {
        var inner = FormatNode(paren.Expression);
        var open = FormatToken(paren.OpenParenToken);
        var close = FormatToken(paren.CloseParenToken);

        if (paren.Expression is VariableExpressionSyntax)
        {
            return Doc.Concat(
                open,
                Doc.Indent(Doc.Concat(Doc.HardLine, inner)),
                Doc.HardLine,
                close);
        }

        return Doc.Group(Doc.Concat(
            open,
            Doc.Indent(Doc.Concat(
                Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
                inner)),
            Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
            close));
    }

    private Doc FormatPrefixUnary(PrefixUnaryExpressionSyntax unary)
    {
        var op = FormatToken(unary.OperatorToken);
        var needsSpace = unary.OperatorToken.Kind == SyntaxKind.NotKeyword;
        if (unary.Operand is VariableExpressionSyntax)
        {
            return Doc.Concat(
                op,
                Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(unary.Operand))));
        }

        return needsSpace
            ? Doc.Concat(op, Doc.Space, FormatNode(unary.Operand))
            : Doc.Concat(op, FormatNode(unary.Operand));
    }

    /// <summary>
    /// Iteratively flattens left-associative binary spines of the same precedence level so deeply
    /// nested chains (50,000+ terms) never overflow the call stack and wrap cleanly on operators.
    /// </summary>
    private Doc FormatBinaryChain(BinaryExpressionSyntax root)
    {
        var rootPrec = DaxSyntaxFacts.GetBinaryOperatorPrecedence(root.OperatorToken.Kind);
        var operands = new List<ExpressionSyntax>(4);
        var operators = new List<SyntaxToken>(4);

        var cur = root;
        while (true)
        {
            operators.Add(cur.OperatorToken);
            operands.Add(cur.Right);
            if (cur.Left is BinaryExpressionSyntax leftBin &&
                DaxSyntaxFacts.GetBinaryOperatorPrecedence(leftBin.OperatorToken.Kind) == rootPrec &&
                !DaxSyntaxFacts.IsRightAssociative(leftBin.OperatorToken.Kind))
            {
                cur = leftBin;
            }
            else
            {
                operands.Add(cur.Left);
                break;
            }
        }

        operands.Reverse();
        operators.Reverse();

        var parts = new List<Doc>(operands.Count * 3);
        parts.Add(FormatNode(operands[0]));

        for (var i = 0; i < operators.Count; i++)
        {
            var opTok = operators[i];
            var rhs = operands[i + 1];
            var breakBeforeOp = opTok.Kind is SyntaxKind.AndAndToken or SyntaxKind.OrOrToken
                or SyntaxKind.PlusToken or SyntaxKind.MinusToken or SyntaxKind.AmpersandToken;

            if (rhs is VariableExpressionSyntax)
            {
                parts.Add(Doc.Space);
                parts.Add(FormatToken(opTok));
                parts.Add(Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(rhs))));
            }
            else if (breakBeforeOp)
            {
                parts.Add(Doc.Indent(Doc.Concat(Doc.Line, FormatToken(opTok), Doc.Space, FormatNode(rhs))));
            }
            else
            {
                parts.Add(Doc.Space);
                parts.Add(FormatToken(opTok));
                parts.Add(Doc.Indent(Doc.Concat(Doc.Line, FormatNode(rhs))));
            }
        }

        return Doc.Group(Doc.Concat(parts));
    }

    private Doc FormatCallExpression(CallExpressionSyntax call)
    {
        var nameDoc = FormatNode(call.Name);
        var argList = call.ArgumentList;
        var args = argList.Arguments;
        var open = FormatToken(argList.OpenParenToken);
        var close = FormatToken(argList.CloseParenToken);

        if (args.Count == 0)
        {
            return Doc.Concat(nameDoc, _openParenGap, open, close);
        }

        var forceBreak = ShouldForceBreakCall(call);
        var innerParts = new List<Doc>(args.Count * 4);
        for (var i = 0; i < args.Count; i++)
        {
            if (i > 0)
            {
                var sep = args.GetSeparator(i - 1);
                if (HasToken(sep))
                {
                    if (_options.LeadingCommas && !HasComments(sep))
                    {
                        innerParts.Add(Doc.IfBreak(
                            Doc.Concat(Doc.HardLine, FormatToken(sep), Doc.Space),
                            Doc.Concat(FormatToken(sep), Doc.Space)));
                    }
                    else
                    {
                        innerParts.Add(FormatToken(sep));
                        innerParts.Add(Doc.Line);
                    }
                }
                else
                {
                    innerParts.Add(Doc.Line);
                }
            }
            innerParts.Add(FormatNode(args[i]));
        }

        // Preserve any trailing separator (e.g. F(1,) where a final OmittedArgumentSyntax was attached).
        if (args.SeparatorCount >= args.Count && args.Count > 0)
        {
            var trailingSep = args.GetSeparator(args.Count - 1);
            if (HasToken(trailingSep))
                innerParts.Add(FormatToken(trailingSep));
        }

        var body = Doc.Concat(
            open,
            Doc.Indent(Doc.Concat(
                Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
                Doc.Concat(innerParts))),
            Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
            close);

        return Doc.Group(Doc.Concat(nameDoc, _openParenGap, body), shouldBreak: forceBreak);
    }

    private static bool ShouldForceBreakCall(CallExpressionSyntax call)
    {
        var args = call.ArgumentList.Arguments;
        if (args.Count == 0) return false;

        foreach (var arg in args)
        {
            if (arg is ArgumentSyntax a && a.Expression is VariableExpressionSyntax)
                return true;
        }

        if (MultiLinePreferredFunctions.Contains(call.FunctionName))
        {
            if (args.Count >= 3) return true;
            if (args.Count == 2)
            {
                // Expand 2-arg CALCULATE / FILTER / etc. when either arg is itself a complex nested call.
                foreach (var arg in args)
                {
                    if (arg is ArgumentSyntax a && a.Expression is CallExpressionSyntax inner && inner.ArgumentList.Arguments.Count >= 2)
                        return true;
                }
            }
        }

        return false;
    }

    private Doc FormatVariableExpression(VariableExpressionSyntax varExpr)
    {
        var parts = new List<Doc>(varExpr.Declarations.Count * 2 + 2);
        for (var i = 0; i < varExpr.Declarations.Count; i++)
        {
            if (i > 0) parts.Add(Doc.HardLine);
            parts.Add(FormatVariableDeclaration(varExpr.Declarations[i]));
        }

        if (varExpr.Declarations.Count > 0)
            parts.Add(Doc.HardLine);

        parts.Add(FormatReturnClause(varExpr.Return));
        return Doc.Concat(parts);
    }

    private Doc FormatVariableDeclaration(VariableDeclarationSyntax decl)
    {
        return Doc.Concat(
            FormatToken(decl.VarKeyword),
            Doc.Space,
            FormatToken(decl.Identifier),
            Doc.Space,
            FormatToken(decl.EqualsToken),
            FormatAssignedExpression(decl.Initializer));
    }

    private Doc FormatReturnClause(ReturnClauseSyntax ret)
    {
        var expr = ret.Expression;
        return Doc.Concat(
            FormatToken(ret.ReturnKeyword),
            Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(expr))));
    }

    private Doc FormatAssignedExpression(ExpressionSyntax expr)
    {
        if (expr is VariableExpressionSyntax)
        {
            return Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(expr)));
        }

        if (expr is CallExpressionSyntax call && ShouldForceBreakCall(call))
        {
            return Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(expr)));
        }

        return Doc.Group(Doc.Indent(Doc.Concat(Doc.Line, FormatNode(expr))));
    }

    private Doc FormatTableConstructor(TableConstructorExpressionSyntax table)
    {
        var elements = table.Elements;
        var open = FormatToken(table.OpenBraceToken);
        var close = FormatToken(table.CloseBraceToken);

        if (elements.Count == 0)
            return Doc.Concat(open, close);

        var items = FormatSeparatedItems(elements);
        return Doc.Group(Doc.Concat(
            open,
            Doc.Indent(Doc.Concat(Doc.Line, items)),
            Doc.Line,
            close));
    }

    private Doc FormatRowConstructor(RowConstructorExpressionSyntax row)
    {
        var fields = row.Fields;
        var open = FormatToken(row.OpenParenToken);
        var close = FormatToken(row.CloseParenToken);

        if (fields.Count == 0)
            return Doc.Concat(open, close);

        var items = FormatSeparatedItems(fields);
        return Doc.Group(Doc.Concat(
            open,
            Doc.Indent(Doc.Concat(Doc.IfBreak(Doc.SoftLine, _parenInnerFlat), items)),
            Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
            close));
    }

    private Doc FormatLambda(LambdaExpressionSyntax lambda)
    {
        var head = Doc.Concat(FormatParameterList(lambda.ParameterList), Doc.Space, FormatToken(lambda.ArrowToken));
        if (lambda.Body is VariableExpressionSyntax || (lambda.Body is CallExpressionSyntax c && ShouldForceBreakCall(c)))
        {
            return Doc.Concat(head, Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(lambda.Body))));
        }

        return Doc.Group(Doc.Concat(head, Doc.Indent(Doc.Concat(Doc.Line, FormatNode(lambda.Body)))));
    }

    private Doc FormatParameterList(ParameterListSyntax paramList)
    {
        var parameters = paramList.Parameters;
        var open = FormatToken(paramList.OpenParenToken);
        var close = FormatToken(paramList.CloseParenToken);

        if (parameters.Count == 0)
            return Doc.Concat(open, close);

        var items = FormatSeparatedItems(parameters);
        return Doc.Group(Doc.Concat(
            open,
            Doc.Indent(Doc.Concat(Doc.IfBreak(Doc.SoftLine, _parenInnerFlat), items)),
            Doc.IfBreak(Doc.SoftLine, _parenInnerFlat),
            close));
    }

    private Doc FormatParameter(ParameterSyntax param)
    {
        var parts = new List<Doc>(4) { FormatToken(param.Identifier) };
        if (param.TypeClause is not null)
        {
            parts.Add(Doc.Space);
            parts.Add(FormatParameterTypeClause(param.TypeClause));
        }
        if (param.Default is not null)
        {
            parts.Add(Doc.Space);
            parts.Add(FormatNode(param.Default));
        }
        return Doc.Concat(parts);
    }

    private Doc FormatParameterTypeClause(ParameterTypeClauseSyntax clause)
    {
        var parts = new List<Doc>(clause.Hints.Count * 2 + 1)
        {
            FormatToken(clause.ColonToken)
        };
        foreach (var hint in clause.Hints)
        {
            parts.Add(Doc.Space);
            parts.Add(FormatToken(hint.Token));
        }
        return Doc.Concat(parts);
    }

    private Doc FormatAnnotatedDefinition(
        SyntaxToken keyword,
        NameSyntax name,
        SyntaxToken equalsToken,
        ExpressionSyntax body,
        SyntaxList<DefinitionAnnotationSyntax> annotations)
    {
        var parts = new List<Doc>(annotations.Count * 2 + 6)
        {
            FormatToken(keyword),
            Doc.Space,
            FormatNode(name),
            Doc.Space,
            FormatToken(equalsToken),
            FormatAssignedExpression(body)
        };

        if (annotations.Count > 0)
        {
            var annParts = new List<Doc>(annotations.Count * 2);
            for (var i = 0; i < annotations.Count; i++)
            {
                annParts.Add(Doc.HardLine);
                annParts.Add(FormatNode(annotations[i]));
            }
            parts.Add(Doc.Indent(Doc.Concat(annParts)));
        }

        return Doc.Concat(parts);
    }

    private Doc FormatEvaluateStatement(EvaluateStatementSyntax eval)
    {
        var parts = new List<Doc>(8)
        {
            FormatToken(eval.EvaluateKeyword),
            Doc.Indent(Doc.Concat(Doc.HardLine, FormatNode(eval.Expression)))
        };

        if (eval.VisualShape is not null)
        {
            parts.Add(Doc.HardLine);
            parts.Add(FormatVisualShapeClause(eval.VisualShape));
        }

        if (eval.OrderBy is not null)
        {
            parts.Add(Doc.HardLine);
            parts.Add(FormatOrderByClause(eval.OrderBy));
        }

        if (eval.StartAt is not null)
        {
            parts.Add(Doc.HardLine);
            parts.Add(FormatStartAtClause(eval.StartAt));
        }

        return Doc.Concat(parts);
    }

    private Doc FormatOrderByClause(OrderByClauseSyntax orderBy)
    {
        var header = Doc.Concat(FormatToken(orderBy.OrderKeyword), Doc.Space, FormatToken(orderBy.ByKeyword));
        if (orderBy.Items.Count == 0) return header;
        var items = FormatSeparatedItems(orderBy.Items);
        return Doc.Group(Doc.Concat(header, Doc.Indent(Doc.Concat(Doc.Line, items))));
    }

    private Doc FormatStartAtClause(StartAtClauseSyntax startAt)
    {
        var header = Doc.Concat(FormatToken(startAt.StartKeyword), Doc.Space, FormatToken(startAt.AtKeyword));
        if (startAt.Values.Count == 0) return header;
        var items = FormatSeparatedItems(startAt.Values);
        return Doc.Group(Doc.Concat(header, Doc.Indent(Doc.Concat(Doc.Line, items))));
    }

    private Doc FormatVisualShapeClause(VisualShapeClauseSyntax shape)
    {
        var parts = new List<Doc>(shape.Axes.Count * 2 + 6)
        {
            FormatToken(shape.WithKeyword),
            Doc.Space,
            FormatToken(shape.VisualKeyword),
            Doc.Space,
            FormatToken(shape.ShapeKeyword)
        };

        var bodyParts = new List<Doc>(shape.Axes.Count * 2 + 2);
        foreach (var axis in shape.Axes)
        {
            bodyParts.Add(Doc.HardLine);
            bodyParts.Add(FormatVisualAxisClause(axis));
        }
        if (shape.Densify is not null)
        {
            bodyParts.Add(Doc.HardLine);
            bodyParts.Add(FormatNode(shape.Densify));
        }

        if (bodyParts.Count > 0)
            parts.Add(Doc.Indent(Doc.Concat(bodyParts)));

        return Doc.Concat(parts);
    }

    private Doc FormatVisualAxisClause(VisualAxisClauseSyntax axis)
    {
        var parts = new List<Doc>(axis.Clauses.Count * 2 + 6)
        {
            FormatToken(axis.AxisKeyword),
            Doc.Space,
            FormatNode(axis.AxisId)
        };

        var subParts = new List<Doc>(axis.Clauses.Count * 2 + 4);
        foreach (var clause in axis.Clauses)
        {
            subParts.Add(Doc.HardLine);
            subParts.Add(FormatNode(clause));
        }
        if (axis.OrderBy is not null)
        {
            subParts.Add(Doc.HardLine);
            subParts.Add(FormatOrderByClause(axis.OrderBy));
        }
        if (HasToken(axis.BlanksToken))
        {
            subParts.Add(Doc.HardLine);
            subParts.Add(HasToken(axis.BlanksPositionToken)
                ? Doc.Concat(FormatToken(axis.BlanksToken), Doc.Space, FormatToken(axis.BlanksPositionToken))
                : FormatToken(axis.BlanksToken));
        }

        if (subParts.Count > 0)
            parts.Add(Doc.Indent(Doc.Concat(subParts)));

        return Doc.Concat(parts);
    }

    private Doc FormatVisualListClause(SyntaxToken keyword, SeparatedSyntaxList<ExpressionSyntax> items)
    {
        var kw = FormatToken(keyword);
        if (items.Count == 0) return kw;
        return Doc.Group(Doc.Concat(kw, Doc.Indent(Doc.Concat(Doc.Line, FormatSeparatedItems(items)))));
    }

    private Doc FormatUnknownStatement(UnknownStatementSyntax unknown)
    {
        var parts = new List<Doc>(unknown.Tokens.Count * 2);
        for (var i = 0; i < unknown.Tokens.Count; i++)
        {
            if (i > 0) parts.Add(Doc.Space);
            parts.Add(FormatToken(unknown.Tokens[i]));
        }
        return Doc.Concat(parts);
    }

    private Doc FormatFallback(SyntaxNode node)
    {
        var parts = new List<Doc>();
        var first = true;
        foreach (var tok in node.DescendantTokens(descendIntoStructuredTrivia: false))
        {
            if (!HasToken(tok) && !HasComments(tok)) continue;
            if (!first) parts.Add(Doc.Space);
            parts.Add(FormatToken(tok));
            first = false;
        }
        return Doc.Concat(parts);
    }

    private Doc FormatSeparatedItems<TNode>(SeparatedSyntaxList<TNode> list) where TNode : SyntaxNode
    {
        var parts = new List<Doc>(list.Count * 3);
        for (var i = 0; i < list.Count; i++)
        {
            if (i > 0)
            {
                var sep = list.GetSeparator(i - 1);
                if (HasToken(sep))
                {
                    if (_options.LeadingCommas && !HasComments(sep))
                    {
                        parts.Add(Doc.IfBreak(
                            Doc.Concat(Doc.HardLine, FormatToken(sep), Doc.Space),
                            Doc.Concat(FormatToken(sep), Doc.Space)));
                    }
                    else
                    {
                        parts.Add(FormatToken(sep));
                        parts.Add(Doc.Line);
                    }
                }
                else
                {
                    parts.Add(Doc.Line);
                }
            }
            parts.Add(FormatNode(list[i]));
        }
        return Doc.Concat(parts);
    }

    private Doc FormatToken(SyntaxToken token)
    {
        if (token.Kind == SyntaxKind.None) return Doc.Empty;

        var parts = new List<Doc>(4);
        AppendLeadingTrivia(parts, token.LeadingTrivia);

        if (!token.IsMissing && token.Text.Length > 0)
        {
            parts.Add(Doc.Text(FormatTokenText(token)));
        }

        AppendTrailingTrivia(parts, token.TrailingTrivia);
        return Doc.Concat(parts);
    }

    private string FormatTokenText(SyntaxToken token)
    {
        if (!DaxSyntaxFacts.IsKeyword(token.Kind))
            return token.Text;

        return _options.KeywordCasing switch
        {
            DaxKeywordCasing.Uppercase => DaxSyntaxFacts.GetFixedText(token.Kind) ?? token.Text.ToUpperInvariant(),
            DaxKeywordCasing.Lowercase => (DaxSyntaxFacts.GetFixedText(token.Kind) ?? token.Text).ToLowerInvariant(),
            _ => token.Text
        };
    }

    private void AppendLeadingTrivia(List<Doc> parts, SyntaxTriviaList trivia)
    {
        if (trivia.Count == 0) return;

        var eolCount = 0;
        var emittedComment = false;
        for (var i = 0; i < trivia.Count; i++)
        {
            var item = trivia[i];
            if (item.Kind == SyntaxKind.EndOfLineTrivia)
            {
                eolCount++;
                continue;
            }

            if (item.Kind == SyntaxKind.WhitespaceTrivia)
                continue;

            if (item.Kind == SyntaxKind.SkippedTokensTrivia)
            {
                parts.Add(Doc.Text(item.ToFullString().Trim()));
                parts.Add(Doc.Space);
                eolCount = 0;
                continue;
            }

            if (DaxSyntaxFacts.IsCommentTrivia(item.Kind))
            {
                if (emittedComment)
                    parts.Add(eolCount >= 2 ? Doc.BlankLine : Doc.HardLine);

                if (item.Kind == SyntaxKind.DelimitedCommentTrivia)
                {
                    parts.Add(Doc.Text(NormalizeDelimitedComment(item.Text)));
                    var hasNewlineAfter = HasNewLineBeforeNextNonWhitespace(trivia, i + 1);
                    parts.Add(hasNewlineAfter ? Doc.HardLine : Doc.Space);
                }
                else
                {
                    parts.Add(Doc.LineComment(item.Text.TrimEnd(' ', '\t')));
                    parts.Add(Doc.HardLine);
                }

                emittedComment = true;
                eolCount = 0;
            }
        }
    }

    private void AppendTrailingTrivia(List<Doc> parts, SyntaxTriviaList trivia)
    {
        if (trivia.Count == 0) return;

        for (var i = 0; i < trivia.Count; i++)
        {
            var item = trivia[i];
            if (item.Kind is SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia)
                continue;

            if (item.Kind == SyntaxKind.SkippedTokensTrivia)
            {
                parts.Add(Doc.Space);
                parts.Add(Doc.Text(item.ToFullString().Trim()));
                continue;
            }

            if (DaxSyntaxFacts.IsCommentTrivia(item.Kind))
            {
                parts.Add(Doc.Space);
                if (item.Kind == SyntaxKind.DelimitedCommentTrivia)
                    parts.Add(Doc.Text(NormalizeDelimitedComment(item.Text)));
                else
                    parts.Add(Doc.LineComment(item.Text.TrimEnd(' ', '\t')));
            }
        }
    }

    private void AppendEofComments(List<Doc> parts, SyntaxToken eof)
    {
        if (!HasComments(eof) && !HasSkippedTrivia(eof)) return;

        var eofParts = new List<Doc>();
        AppendLeadingTrivia(eofParts, eof.LeadingTrivia);
        if (eofParts.Count > 0)
        {
            parts.Add(Doc.HardLine);
            parts.Add(Doc.Concat(eofParts));
        }
    }

    private string NormalizeDelimitedComment(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal)
               .Replace("\r", "\n", StringComparison.Ordinal)
               .Replace("\n", _options.NewLine, StringComparison.Ordinal);

    private static bool HasNewLineBeforeNextNonWhitespace(SyntaxTriviaList trivia, int startIndex)
    {
        for (var i = startIndex; i < trivia.Count; i++)
        {
            var kind = trivia[i].Kind;
            if (kind == SyntaxKind.EndOfLineTrivia) return true;
            if (kind != SyntaxKind.WhitespaceTrivia) return false;
        }
        return false;
    }

    private static bool HasToken(SyntaxToken token)
        => token.Kind != SyntaxKind.None && !token.IsMissing && token.Text.Length > 0;

    private static bool HasComments(SyntaxToken token)
    {
        foreach (var t in token.LeadingTrivia)
            if (DaxSyntaxFacts.IsCommentTrivia(t.Kind)) return true;
        foreach (var t in token.TrailingTrivia)
            if (DaxSyntaxFacts.IsCommentTrivia(t.Kind)) return true;
        return false;
    }

    private static bool HasSkippedTrivia(SyntaxToken token)
    {
        foreach (var t in token.LeadingTrivia)
            if (t.Kind == SyntaxKind.SkippedTokensTrivia) return true;
        foreach (var t in token.TrailingTrivia)
            if (t.Kind == SyntaxKind.SkippedTokensTrivia) return true;
        return false;
    }
}
