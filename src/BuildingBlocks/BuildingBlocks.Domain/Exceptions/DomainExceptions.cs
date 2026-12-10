namespace BuildingBlocks.Domain.Exceptions;

public class DomainException : Exception
{
    public string Code { get; }

    public DomainException(string message, string code = "domain_error") : base(message)
    {
        Code = code;
    }
}

public class NotFoundException : DomainException
{
    public NotFoundException(string resourceName, object key)
        : base($"{resourceName} ({key}) bulunamadı.", "not_found")
    {
    }

    public NotFoundException(string message)
        : base(message, "not_found")
    {
    }
}

public class ForbiddenException : DomainException
{
    public ForbiddenException(string message = "Bu işlem için yetkiniz bulunmamaktadır.")
        : base(message, "forbidden")
    {
    }
}

public class UnauthorizedException : DomainException
{
    public UnauthorizedException(string message = "Kimlik doğrulama başarısız.")
        : base(message, "unauthorized")
    {
    }
}

public class ConflictException : DomainException
{
    public ConflictException(string message)
        : base(message, "conflict")
    {
    }
}
