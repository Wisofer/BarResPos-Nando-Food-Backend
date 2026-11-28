using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace BarRestPOS.Models.Entities;

[Table("CostosEstados")]
public class CostosEstado
{
    public int Id { get; set; }

    [Required]
    [MaxLength(50)]
    public string Clave { get; set; } = "Principal";

    [Required]
    [Column(TypeName = "TEXT")]
    public string DatosJson { get; set; } = string.Empty;

    public DateTime FechaCreacion { get; set; } = DateTime.Now;
    public DateTime? FechaActualizacion { get; set; }

    [MaxLength(200)]
    public string? UsuarioActualizacion { get; set; }
}

