using SGSFramework.Core.Abstractions.Events;
using System;
using System.Collections.Generic;

namespace SGSFramework.Core.Abstractions.Entities.Base
{
    public abstract class BaseEntity : IEntity<Guid>, IBaseEntity
    {
        public Guid Id { get; set; }

        protected BaseEntity()
        {
            Id = Guid.NewGuid();
        }

        private List<Event>? _domainEvents;

        public IReadOnlyCollection<Event> DomainEvents => _domainEvents?.AsReadOnly() ?? (IReadOnlyCollection<Event>)Array.Empty<Event>();

        public void AddDomainEvent(Event domainEvent)
        {
            _domainEvents ??= new List<Event>();
            _domainEvents.Add(domainEvent);
        }

        public void RemoveDomainEvent(Event domainEvent)
        {
            _domainEvents?.Remove(domainEvent);
        }

        public void ClearDomainEvents()
        {
            _domainEvents?.Clear();
        }
    }
}