using System;
using Cecilifier.Core.AST;
using Microsoft.CodeAnalysis;

namespace Cecilifier.Core.Mappings
{
    public ref struct LineInformationTracker : IDisposable
    {
        private readonly IVisitorContext _context;
        private readonly Location _location;
        private Mapping _current;

        private LineInformationTracker(IVisitorContext context, SyntaxNode node) : this(context, node.GetLocation()) { }
        private LineInformationTracker(IVisitorContext context, SyntaxToken token) : this(context, token.GetLocation()) { }
        
        private LineInformationTracker(IVisitorContext context, Location location)
        {
            _context = context;
            _location = location;
            _current = new Mapping();

            BeginSourceElement();
        }

        public void Dispose()
        {
            EndSourceElement();
        }

        public void Discard()
        {
            _context.Mappings.Remove(_current);
            _current = null;
        }

        public static LineInformationTracker Track<TNodeKind>(IVisitorContext context, TNodeKind node) => node switch
        {
            SyntaxNode syntaxNode => new(context, syntaxNode),
            SyntaxToken token => new(context, token),
            _ => throw new NotSupportedException($"Node {node.GetType()} is not supported.")
        };

        private void BeginSourceElement()
        {
            var sourceStart = _location.GetLineSpan();

            _current.Source.Begin.Line = sourceStart.StartLinePosition.Line + 1;
            _current.Source.Begin.Column = sourceStart.StartLinePosition.Character + 1;
            _current.Source.End.Line = sourceStart.EndLinePosition.Line + 1;
            _current.Source.End.Column = sourceStart.EndLinePosition.Character + 1;

            _current.Cecilified.Begin.Line = _context.CecilifiedLineNumber;
            _context.Mappings.Add(_current);
        }

        private void EndSourceElement()
        {
            if (_current != null)
                _current.Cecilified.End.Line = _context.CecilifiedLineNumber;
        }
    }
}
