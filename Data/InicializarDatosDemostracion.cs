using System;
using System.Collections.Generic;
using System.Linq;
using BarRestPOS.Models.Entities;
using Microsoft.Extensions.Logging;

namespace BarRestPOS.Data;

public static class InicializarDatosDemostracion
{
    public static void Inicializar(ApplicationDbContext context, ILogger logger)
    {
        try
        {
            var yaInicializado = context.Configuraciones
                .Any(c => c.Clave == "Sistema:DatosDemostracionInicializados");

            if (yaInicializado)
            {
                logger.LogInformation("Los datos de demostración ya fueron inicializados en el pasado. Se omite el siembro.");
                return;
            }

            // Candado adicional: si la base de datos ya tiene actividad o registros del cliente, jamás insertar datos de demostración
            bool baseDeDatosEnUso = context.Facturas.Any()
                || context.Servicios.Any()
                || context.CategoriasProducto.Any()
                || context.Mesas.Any()
                || context.Ubicaciones.Any();

            if (baseDeDatosEnUso)
            {
                context.Configuraciones.Add(new Configuracion
                {
                    Clave = "Sistema:DatosDemostracionInicializados",
                    Valor = "true",
                    Descripcion = "Base de datos existente detectada; se omite siembro de demostración.",
                    UsuarioActualizacion = "Sistema"
                });
                context.SaveChanges();
                logger.LogInformation("Base de datos con información previa del cliente detectada. Se bloquea y omite cualquier siembro por defecto.");
                return;
            }

            logger.LogInformation("=== INICIANDO SIEMBRO DE DATOS DE DEMOSTRACIÓN ===");

            // 1. Inicializar Ubicaciones si no existen
            if (!context.Ubicaciones.Any())
            {
                var ubicaciones = new List<Ubicacion>
                {
                    new Ubicacion { Nombre = "Salón", Descripcion = "Área principal", Activo = true, FechaCreacion = DateTime.Now },
                    new Ubicacion { Nombre = "Barra", Descripcion = "Asientos en barra", Activo = true, FechaCreacion = DateTime.Now }
                };
                context.Ubicaciones.AddRange(ubicaciones);
                context.SaveChanges();
            }

            // 2. Inicializar Mesas si no existen
            if (!context.Mesas.Any())
            {
                var sala = context.Ubicaciones.FirstOrDefault(u => u.Nombre == "Salón");
                var barra = context.Ubicaciones.FirstOrDefault(u => u.Nombre == "Barra");

                var mesas = new List<Mesa>();

                if (sala != null)
                {
                    for(int i = 1; i <= 10; i++)
                    {
                        mesas.Add(new Mesa { Numero = $"Mesa {i}", Capacidad = 4, Estado = "Libre", UbicacionId = sala.Id, Activo = true, FechaCreacion = DateTime.Now });
                    }
                }

                if (barra != null)
                {
                    for(int i = 1; i <= 10; i++)
                    {
                        mesas.Add(new Mesa { Numero = $"Barra {i}", Capacidad = 1, Estado = "Libre", UbicacionId = barra.Id, Activo = true, FechaCreacion = DateTime.Now });
                    }
                }

                if (mesas.Any())
                {
                    context.Mesas.AddRange(mesas);
                    context.SaveChanges();
                }
            }

            // 3. Inicializar Categorías de Producto si no existen
            if (!context.CategoriasProducto.Any())
            {
                var categorias = new List<CategoriaProducto>
                {
                    new CategoriaProducto { Nombre = "Hamburguesas", Descripcion = "Hamburguesas de Res y Pollo", ColorHex = "#ef4444", IconoNombre = "UtensilsCrossed", Orden = 1, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Alitas", Descripcion = "Alitas con salsas variadas", ColorHex = "#f97316", IconoNombre = "Flame", Orden = 2, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Tacos", Descripcion = "Tacos al Pastor y Birria", ColorHex = "#eab308", IconoNombre = "UtensilsCrossed", Orden = 3, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Quesadillas", Descripcion = "Quesadillas y Quesabirria", ColorHex = "#facc15", IconoNombre = "UtensilsCrossed", Orden = 4, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Subway", Descripcion = "Subway de Res y Pollo", ColorHex = "#22c55e", IconoNombre = "UtensilsCrossed", Orden = 5, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Nachos", Descripcion = "Nachos de Pollo, Res o Mixto", ColorHex = "#eab308", IconoNombre = "UtensilsCrossed", Orden = 6, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "De Todo Un Poco", Descripcion = "Salchipapas, Deditos, Burritos", ColorHex = "#a855f7", IconoNombre = "ChefHat", Orden = 7, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Extras", Descripcion = "Papas y Queso", ColorHex = "#94a3b8", IconoNombre = "UtensilsCrossed", Orden = 8, RequiereCocina = true, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Bebidas", Descripcion = "Sodas, agua y refrescos", ColorHex = "#3b82f6", IconoNombre = "GlassWater", Orden = 9, RequiereCocina = false, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Frescos Naturales", Descripcion = "Jugos naturales y batidos de frutas", ColorHex = "#ef4444", IconoNombre = "GlassWater", Orden = 10, RequiereCocina = false, Activo = true, FechaCreacion = DateTime.Now },
                    new CategoriaProducto { Nombre = "Café", Descripcion = "Café y bebidas especiales", ColorHex = "#3b82f6", IconoNombre = "UtensilsCrossed", Orden = 11, RequiereCocina = false, Activo = true, FechaCreacion = DateTime.Now }
                };

                context.CategoriasProducto.AddRange(categorias);
                context.SaveChanges();
            }

            // 4. Inicializar Productos (Servicios) si no existen
            if (!context.Servicios.Any())
            {
                var cats = context.CategoriasProducto.ToList();
                var catHamburguesas = cats.FirstOrDefault(c => c.Nombre == "Hamburguesas");
                var catAlitas = cats.FirstOrDefault(c => c.Nombre == "Alitas");
                var catTacos = cats.FirstOrDefault(c => c.Nombre == "Tacos");
                var catQuesadillas = cats.FirstOrDefault(c => c.Nombre == "Quesadillas");
                var catSubway = cats.FirstOrDefault(c => c.Nombre == "Subway");
                var catNachos = cats.FirstOrDefault(c => c.Nombre == "Nachos");
                var catDeTodo = cats.FirstOrDefault(c => c.Nombre == "De Todo Un Poco");
                var catExtras = cats.FirstOrDefault(c => c.Nombre == "Extras");
                var catBebidas = cats.FirstOrDefault(c => c.Nombre == "Bebidas");
                var catFrescosNaturales = cats.FirstOrDefault(c => c.Nombre == "Frescos Naturales");
                var catCafe = cats.FirstOrDefault(c => c.Nombre == "Café");

                var productos = new List<Servicio>
                {
                    // Hamburguesas
                    new Servicio { Codigo = "HMB01", Nombre = "Hamburguesa de Res", Precio = 200, Categoria = "Comidas", CategoriaProductoId = catHamburguesas?.Id },
                    new Servicio { Codigo = "HMB02", Nombre = "Hamburguesa de Pollo", Precio = 190, Categoria = "Comidas", CategoriaProductoId = catHamburguesas?.Id },
                    new Servicio { Codigo = "HMB03", Nombre = "Nando Hamburguesa", Precio = 260, Categoria = "Comidas", CategoriaProductoId = catHamburguesas?.Id },

                    // Alitas (Base)
                    new Servicio { Codigo = "ALI01", Nombre = "Alitas", Precio = 250, Categoria = "Comidas", CategoriaProductoId = catAlitas?.Id },

                    // Tacos
                    new Servicio { Codigo = "TAC01", Nombre = "Taco al Pastor", Precio = 170, Categoria = "Comidas", CategoriaProductoId = catTacos?.Id },
                    new Servicio { Codigo = "TAC02", Nombre = "Taco de Birria", Precio = 230, Categoria = "Comidas", CategoriaProductoId = catTacos?.Id },

                    // Quesadillas
                    new Servicio { Codigo = "QUE01", Nombre = "Quesadilla", Precio = 140, Categoria = "Comidas", CategoriaProductoId = catQuesadillas?.Id },
                    new Servicio { Codigo = "QUE02", Nombre = "Quesabirria", Precio = 220, Categoria = "Comidas", CategoriaProductoId = catQuesadillas?.Id },

                    // Subway
                    new Servicio { Codigo = "SUB01", Nombre = "Subway de Res", Precio = 200, Categoria = "Comidas", CategoriaProductoId = catSubway?.Id },
                    new Servicio { Codigo = "SUB02", Nombre = "Subway de Pollo", Precio = 170, Categoria = "Comidas", CategoriaProductoId = catSubway?.Id },

                    // Nachos
                    new Servicio { Codigo = "NAC01", Nombre = "Nachos de Pollo", Precio = 220, Categoria = "Comidas", CategoriaProductoId = catNachos?.Id },
                    new Servicio { Codigo = "NAC02", Nombre = "Nachos de Res", Precio = 220, Categoria = "Comidas", CategoriaProductoId = catNachos?.Id },
                    new Servicio { Codigo = "NAC03", Nombre = "Nachos Mixto", Precio = 240, Categoria = "Comidas", CategoriaProductoId = catNachos?.Id },

                    // De todo un poco
                    new Servicio { Codigo = "VAR01", Nombre = "Salchipapa de Pollo o Res", Precio = 190, Categoria = "Comidas", CategoriaProductoId = catDeTodo?.Id },
                    new Servicio { Codigo = "VAR02", Nombre = "Deditos de Pollo", Precio = 180, Categoria = "Comidas", CategoriaProductoId = catDeTodo?.Id },
                    new Servicio { Codigo = "VAR03", Nombre = "Palomitas de Pollo", Precio = 150, Categoria = "Comidas", CategoriaProductoId = catDeTodo?.Id },
                    new Servicio { Codigo = "VAR04", Nombre = "Burritos", Precio = 180, Categoria = "Comidas", CategoriaProductoId = catDeTodo?.Id },

                    // Extras
                    new Servicio { Codigo = "EXT01", Nombre = "Papas", Precio = 70, Categoria = "Comidas", CategoriaProductoId = catExtras?.Id },
                    new Servicio { Codigo = "EXT02", Nombre = "Papas Gajo", Precio = 90, Categoria = "Comidas", CategoriaProductoId = catExtras?.Id },
                    new Servicio { Codigo = "EXT03", Nombre = "Queso Cheddar", Precio = 50, Categoria = "Comidas", CategoriaProductoId = catExtras?.Id },

                    // Bebidas
                    new Servicio { Codigo = "BEB01", Nombre = "Coca Pequeña", Precio = 25, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB02", Nombre = "Coca 12 oz", Precio = 30, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB03", Nombre = "Coca 500 ml", Precio = 35, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB04", Nombre = "Coca Grande", Precio = 65, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB05", Nombre = "Coca 2 Litros", Precio = 80, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB06", Nombre = "Lata", Precio = 30, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB07", Nombre = "Agua 500 ml", Precio = 20, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB08", Nombre = "Agua 1 Litro", Precio = 28, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB09", Nombre = "Agua 2 Litros", Precio = 45, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB10", Nombre = "Del Valle", Precio = 30, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB11", Nombre = "HC Té", Precio = 30, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB12", Nombre = "HC Pequeño", Precio = 25, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },
                    new Servicio { Codigo = "BEB13", Nombre = "Powerade", Precio = 40, Categoria = "Bebidas", CategoriaProductoId = catBebidas?.Id },

                    // Frescos Naturales
                    new Servicio { Codigo = "FRS01", Nombre = "Natural", Precio = 50, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS02", Nombre = "Natural Llevar", Precio = 55, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS03", Nombre = "Piña", Precio = 55, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS04", Nombre = "Fresa", Precio = 60, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS05", Nombre = "Guanábana", Precio = 65, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS06", Nombre = "Mora", Precio = 65, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS07", Nombre = "Fruta Mixta", Precio = 70, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS08", Nombre = "Limonada Hierbabuena", Precio = 60, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },
                    new Servicio { Codigo = "FRS09", Nombre = "Oreo (Batido)", Precio = 85, Categoria = "Frescos Naturales", CategoriaProductoId = catFrescosNaturales?.Id },

                    // Café
                    new Servicio { Codigo = "CAF01", Nombre = "Café", Precio = 30, Categoria = "Café", CategoriaProductoId = catCafe?.Id },
                    new Servicio { Codigo = "CAF02", Nombre = "Café Llevar", Precio = 35, Categoria = "Café", CategoriaProductoId = catCafe?.Id }
                };

                context.Servicios.AddRange(productos);
                context.SaveChanges();
            }

            // 5. Inicializar Modificadores para Alitas
            if (!context.ProductoOpcionGrupos.Any())
            {
                var alitas = context.Servicios.FirstOrDefault(s => s.Nombre == "Alitas");
                if (alitas != null)
                {
                    var grupoSalsas = new ProductoOpcionGrupo
                    {
                        Nombre = "Opciones especiales",
                        Obligatorio = true,
                        MinSeleccion = 1,
                        MaxSeleccion = 1,
                        Activo = true,
                        ServicioId = alitas.Id
                    };
                    context.ProductoOpcionGrupos.Add(grupoSalsas);
                    context.SaveChanges();

                    var opcionesSalsas = new List<ProductoOpcionItem>
                    {
                        new ProductoOpcionItem { Nombre = "Salsa BBQ", PrecioAdicional = 0, GrupoId = grupoSalsas.Id, Activo = true },
                        new ProductoOpcionItem { Nombre = "Salsa Búfalo", PrecioAdicional = 0, GrupoId = grupoSalsas.Id, Activo = true },
                        new ProductoOpcionItem { Nombre = "Salsa Ranch", PrecioAdicional = 0, GrupoId = grupoSalsas.Id, Activo = true }
                    };
                    context.ProductoOpcionItems.AddRange(opcionesSalsas);
                    context.SaveChanges();
                }
            }

            // Guardar bandera persistente en la tabla de configuraciones
            context.Configuraciones.Add(new Configuracion
            {
                Clave = "Sistema:DatosDemostracionInicializados",
                Valor = "true",
                Descripcion = "Indica si los datos por defecto ya se crearon al menos una vez.",
                UsuarioActualizacion = "Sistema"
            });
            context.SaveChanges();
            logger.LogInformation("Bandera de inicialización guardada exitosamente. No se volverá a ejecutar en futuros arranques.");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error al inicializar datos de demostración en la base de datos.");
            throw;
        }
    }
}
