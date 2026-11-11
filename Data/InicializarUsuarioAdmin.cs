using BarRestPOS.Data;
using BarRestPOS.Models.Entities;
using BarRestPOS.Utils;
using Microsoft.EntityFrameworkCore;

namespace BarRestPOS.Data;

public static class InicializarUsuarioAdmin
{
    public static void CrearAdminSiNoExiste(ApplicationDbContext context, ILogger logger)
    {
        try
        {
            // Verificar si ya existe un usuario admin
            var adminExistente = context.Usuarios
                .FirstOrDefault(u => u.NombreUsuario.ToLower() == "admin");

            var contrasenaHash = PasswordHelper.HashPassword("admin");

            if (adminExistente != null)
            {
                // El usuario admin ya existe: se respeta su contraseña y configuración actual sin sobrescribir nada
                logger.LogInformation("El usuario admin ya existe en la base de datos. Se preserva intacto.");
                return;
            }

            // Crear usuario admin
            var admin = new Usuario
            {
                NombreUsuario = "admin",
                Contrasena = contrasenaHash,
                NombreCompleto = "Administrador del Sistema",
                Rol = "Administrador",
                Activo = true
            };

            context.Usuarios.Add(admin);
            context.SaveChanges();

            logger.LogInformation("Usuario admin creado exitosamente. Credenciales: admin/admin");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error al crear el usuario admin en la base de datos.");
            throw; // Re-lanzar para que se vea el error
        }
    }
}

