using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Cecilifier.Core.AST;
using Cecilifier.Core.Extensions;
using Microsoft.CodeAnalysis;

namespace Cecilifier.Core.Mappings
{
    public ref struct LineInformationTracker : IDisposable
    {
        private readonly IVisitorContext _context;
        private readonly Location _sourceLocation;
        private Mapping _current;
        private readonly int _offset;

#if DEBUG
        private string _debugAid;
#endif        

        private LineInformationTracker(IVisitorContext context, SyntaxNode node, int offset) : this(context, node.GetLocation(), offset, GetDebugAid(node)) { }
        private LineInformationTracker(IVisitorContext context, SyntaxToken token, int offset) : this(context, token.GetLocation(), offset, GetDebugAid(token)) { }
        
        private LineInformationTracker(IVisitorContext context, Location sourceLocation, int offset, string debugAid)
        {
            _context = context;
            _sourceLocation = sourceLocation;
            _current = new Mapping();
            _offset  = offset;
#if DEBUG
            _debugAid = debugAid;
#endif        

            BeginSourceElement();
        }
        
        public Mapping Mapping => _current;

        public void AssociatedWith(string associationKey)
        {
            _current.AssociateWith(associationKey);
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

        public static LineInformationTracker Track<TNodeKind>(IVisitorContext context, TNodeKind node, int offset = 0) => node switch
        {
            SyntaxNode syntaxNode => new(context, syntaxNode, offset),
            SyntaxToken token => new(context, token, offset),
            SyntaxReference syntaxRef => new (context, syntaxRef.GetSyntax(), offset), 
            null  => new(),
            _ => throw new NotSupportedException($"Node {node.GetType()} is not supported.")
        };
        
        public static DependentLineInformationTracker TrackRelated(IVisitorContext context, string relatedKey)
        {
            var ret = TryTrackRelated(context, relatedKey);
            if (!ret.IsValid)
                throw new InvalidOperationException($"Related related key {relatedKey} not found.");

            return ret;
        }
        
        public static DependentLineInformationTracker TryTrackRelated(IVisitorContext context, string relatedKey)
        {
            var parent = context.Mappings.SingleOrDefault(m => m.IsAssociatedWith(relatedKey));
            if (parent == null)
                return DependentLineInformationTracker.NotFound;
            
            var mappingBlock = new MappingBlock
            {
                Begin = { Line = context.CecilifiedLineNumber }
            };
            
            parent.Cecilified.Related.Add(mappingBlock);

            return new(context, mappingBlock);
        }

        private void BeginSourceElement()
        {
            var sourceStart = _sourceLocation.GetLineSpan();

            _current.Source.Begin.Line = sourceStart.StartLinePosition.Line + 1;
            _current.Source.Begin.Column = sourceStart.StartLinePosition.Character + 1;
            _current.Source.End.Line = sourceStart.EndLinePosition.Line + 1;
            _current.Source.End.Column = sourceStart.EndLinePosition.Character + 1;
            
#if DEBUG
            _current.DebugAid = _debugAid;
#endif            
            _current.Cecilified.Begin.Line = _context.CecilifiedLineNumber + _offset;
            _context.Mappings.Add(_current);
        }

        private void EndSourceElement()
        {
            if (_current != null)
                _current.Cecilified.End.Line = _context.CecilifiedLineNumber +  _offset;
        }

        private static string GetDebugAid<T>(T token)
        {
#if DEBUG
            return token.ToString().HumanReadableSummary();
#else
            return null;
#endif
        }
    }
}
