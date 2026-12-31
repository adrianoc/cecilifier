using System;
using System.Linq;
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
            _offset  = offset;
#if DEBUG
            _debugAid = debugAid;
            _current = BeginSourceElement(_context, _sourceLocation.GetLineSpan(), _offset,  _debugAid);
#else            
            _current = BeginSourceElement(_context, _sourceLocation.GetLineSpan(), _offset);
#endif
        }
        
        public Mapping Mapping => _current;

        /// <summary>
        ///  Associates the current <see cref="LineInformationTracker"/> with a specified key. 
        /// </summary>
        /// <param name="associationKey">
        /// Key to be used in a future call to <see cref="TrackRelated"/> or <see cref="TrackRelated"/>.
        /// A good candidate is to use the `name of the variable` used to store the value that represents the entity (type definition, method definition, parameter, etc)
        /// covered by the lines tracked by <see cref="_current"/>.
        /// </param>
        /// <remarks>
        /// Use this method when a syntax element (node / token) may generate multiple, non-contiguous blocks of code. 
        /// </remarks>
        public void AssociateWith(string associationKey)
        {
            _current.AssociateWith(associationKey);
        }
        
        public static void AssociateWith(IVisitorContext context, string existingAssociationKey, string associationKey)
        {
            var existing = context.Mappings.SingleOrDefault(m => m.IsAssociatedWith(existingAssociationKey));
            if (existing == null)
                return;
            
            existing.AssociateWith(associationKey);
        }

        public void Dispose()
        {
            EndSourceElement(_context, _current, _offset);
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
        
        internal static Mapping BeginSourceElement(IVisitorContext context, FileLinePositionSpan linePositionSpan, int offset = 0, string debugAid = null)
        {
            var sourceStart = linePositionSpan;

            var mapping = new Mapping();
            
            mapping.Source.Begin.Line = sourceStart.StartLinePosition.Line + 1;
            mapping.Source.Begin.Column = sourceStart.StartLinePosition.Character + 1;
            mapping.Source.End.Line = sourceStart.EndLinePosition.Line + 1;
            mapping.Source.End.Column = sourceStart.EndLinePosition.Character + 1;
            
#if DEBUG
            mapping.DebugAid = debugAid;
#endif            
            mapping.Cecilified.Begin.Line = context.CecilifiedLineNumber + offset;
            context.Mappings.Add(mapping);

            return mapping;
        }
        
        internal static void EndSourceElement(IVisitorContext context, Mapping mapping, int offset = 0)
        {
            if (mapping == null)
                return;
            
            mapping.Cecilified.End.Line = context.CecilifiedLineNumber +  offset;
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
