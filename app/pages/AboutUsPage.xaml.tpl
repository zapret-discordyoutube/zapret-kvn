<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28">
    <PageHeader Title="О нас" Sub="Команда и связь"/>
    <Row Icon="E77B" Title="Команда Zapret" Desc="Разработка, поддержка и инфраструктура"/>
    <Row Icon="E715" Title="Канал с новостями" Desc="Выпуски и заметки об изменениях"><Button Content="Открыть" Padding="16,6"/></Row>
    <Row Icon="E9CE" Title="Сообщить о проблеме" Desc="Диагностический архив прикладывается автоматически"><Button Content="Написать" Padding="16,6"/></Row>
    <Row Icon="EB51" Title="Поддержать проект" Desc="Приложение бесплатное и без рекламы"><Button Content="Поддержать" Style="{StaticResource PrimaryButton}" Padding="16,6"/></Row>
  </StackPanel></ScrollViewer>
</UserControl>
