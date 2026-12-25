"""GcadAI v1 synchronous Windows client."""

from .client import Client, GcadError, discover, make_request
from .transport import Endpoint, TransportError, endpoints

__all__ = ["Client", "Endpoint", "GcadError", "TransportError", "discover", "endpoints", "make_request"]
