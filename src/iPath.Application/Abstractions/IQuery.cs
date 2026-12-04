namespace iPath.Application.Abstractions;

// Marks a read-only request. Infrastructure wraps every other request in a transaction; queries run without one.
public interface IQuery<TResponse>;
