# SCM-50 — Distributed Training Enrolment & Seat Capacity System

- **Student ID:** `049`
- **Assignment Number (`N`):** `50`
- **Project Domain:** Training (`ServiceA`: Enrolment Management / `ServiceB`: Seat Capacity Management)
- **Business Rules:**
  1. Maximum **1 active enrolment per team per course**.
  2. Seat limit per enrolment: **1 to 5 seats** (`maxSeatsPerEnrolment = 5`).
- **Initial Capacities (`assignment-config.json`):**
  - `50-R1` (Cloud Architecture): **70** seats
  - `50-R2` (Distributed Systems): **75** seats
  - `50-R3` (DevOps & Containers): **80** seats

---

## Architecture & Interfaces

| Service | Responsibility | Exposed Protocols | Default Port |
| :--- | :--- | :--- | :--- |
| **ServiceA** (`EnrolmentService`) | Owns enrolments, enforces business rules & JWT/RBAC | REST (HTTP/1.1), OpenAPI/Swagger, SOAP 1.1 + WSDL, WebSockets (`/ws`) | `5001` |
| **ServiceB** (`SeatCapacityService`) | Owns seat capacities & atomic reservations | gRPC (`proto3` over HTTP/2 `h2c`) | `5002` |

---

## Dependency Versions

- **.NET SDK / Runtime:** `.NET 8.0` (`net8.0`)
- **OpenAPI / Swagger:** `Swashbuckle.AspNetCore` `6.6.2`
- **gRPC & Protobuf:** `Grpc.AspNetCore` `2.66.0`, `Grpc.Net.Client` `2.66.0`, `Grpc.Net.ClientFactory` `2.66.0`, `Grpc.Tools` `2.66.0`, `Google.Protobuf` `3.28.2`
- **SOAP 1.1 / WSDL:** `CoreWCF.Primitives` `1.6.0`, `CoreWCF.Http` `1.6.0`
- **JWT Authentication:** `Microsoft.AspNetCore.Authentication.JwtBearer` `8.0.11`, `System.IdentityModel.Tokens.Jwt` `8.2.1`
- **Containers & Orchestration:** Docker Desktop, Kubernetes (`kubectl`), Jenkins / PowerShell CI/CD (`scripts/ci-cd.ps1`)

---

## Repository Structure

```text
SCM-50/
├── assignment-config.json       # Assignment configuration, initial capacities, and business rule limits
├── Protos/capacity.proto        # gRPC proto3 service contract
├── Contracts/
│   ├── availability.wsdl        # Exported SOAP 1.1 WSDL contract
│   └── openapi.json             # Exported OpenAPI 3.0 specification
├── ServiceA/                    # REST, Swagger, SOAP 1.1, WebSocket & JWT service + Dockerfile
├── ServiceB/                    # gRPC capacity service + Dockerfile
├── WsClient/                    # Persistent WebSocket console subscriber client
├── TokenGen/                    # Local JWT generator CLI (reads JWT_SECRET from environment)
├── TestRunner/                  # Automated end-to-end test suite producing evidence logs
├── soap-requests/               # Executable XML SOAP envelopes (valid & invalid fault cases)
├── k8s/                         # Kubernetes Namespace, Deployments, and ClusterIP Services (scm-50)
├── scripts/ci-cd.ps1            # Automated build -> test -> Docker -> Kubernetes deployment pipeline
├── Jenkinsfile                  # Declarative Jenkins pipeline definition
└── evidence/                    # Labelled execution logs for API, security, deployment & pipeline tests